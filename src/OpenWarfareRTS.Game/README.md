# Расширения игры на C#

Для модуля достаточно ссылки на `OpenWarfareRTS.Game`. Подключите его в точке сборки игры, общей для клиента, сервера и проверки повторов. В Godot здесь же можно использовать [GodotContent](../OpenWarfareRTS.Godot/README.md). Код модуля компилируется вместе с игрой или подключается из доверенной библиотеки. Манифесты и сетевые рецепты не загружают исполняемый код.

## Свой вариант запуска

```csharp
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Game;

var manifest = GameManifest.Load("content/game.yaml");
var game = GameBuilder.Standard("example").AddModule(new DuelModule()).Build(manifest);
var inputs = game.LoadDefaultMatch();
var request = game.CreateRequest(DuelModule.Duel, inputs.Map, true);
var prepared = game.Prepare(inputs, request).Require();
using var session = prepared.StartLocal();

sealed class DuelModule : IGameModule
{
    public static readonly MatchPreset<bool> Duel = new("example.duel");
    public string Id => "example.starts";
    public int RulesVersion => 1;

    public void Register(GameRegistration game) =>
        game.AddPreset(Duel, static (map, swap) =>
        {
            if (map.Slots.Count != 2) throw new InvalidDataException("Expected a duel map.");
            return MatchRequest.ForMap(map, 1, (player, start) =>
                Seat.Human(player, swap ? map.Slots[2 - (int)player] : start));
        });
}
```

[GameBuilder](GameBuilder.cs) принимает модули в явном порядке. ID модуля и варианта запуска чувствительны к регистру, содержат от 1 до 96 латинских букв, цифр, точек, дефисов или подчёркиваний. Версия правил положительна. У каждого модуля свой ID, у каждого варианта запуска тоже. Повторный ключ отклоняется даже при другом типе параметров.

`Build` один раз вызывает `Register` каждого модуля до загрузки каталога. Объект [GameRegistration](GameRegistration.cs) действует только внутри этого вызова. При ошибке регистрации создайте новый builder. Передавайте в фабрики неизменяемые данные. Не обращайтесь из них к активной сцене, часам, меню или состоянию другого матча.

У `MatchPreset<T>` тип `T` задаёт данные, которые игра передаёт в `CreateRequest`. Результат проходит обычную проверку в `Prepare`. При воспроизведении `Bind` использует места и параметры из рецепта. Устанавливать исходный вариант запуска для этого не требуется. В OpenWarfareSDK3D такой пример даёт `WillowModule` с флагом `SwapStarts`, в Hyperverse — `HyperverseModule` с настройками сторон и обзора.

## Консоль и повтор с теми же правилами

Соберите игру с тем же ID, манифестом и игровыми модулями. Удобно вынести общий вызов `GameBuilder` в отдельную библиотеку или подключить одни исходники в два проекта. Оформление и ввод могут остаться в Godot. Внешний пример — `OpenWarfareSDK3D/cli/Willow.csproj`.

`PreparedMatch.RunHeadless` входит в Game. Для записи и чтения добавьте пакет `OpenWarfareRTS.Game.Network` и импорт `OpenWarfareRTS.Game.Networking`. Пример продолжает подготовку выше. Здесь `commands` — массив `WorldCommand` с уже проставленными тиком, игроком и номером команды.

```csharp
var direct = prepared.RunHeadless(120, commands);
var recorded = MatchReplay.Record(path, prepared, 120, commands);
using var history = File.OpenRead(path);
var replayed = MatchReplay.Replay(history, game, manifest.Files.Read);
if (direct != recorded || direct != replayed)
    throw new InvalidDataException("Replay diverged.");
```

Каждый запуск создаёт свой мир и освобождает его перед возвратом. Команды должны попасть в тики от 1 до заданного горизонта. Внутри тика порядок сохраняется. Планировщики не запускаются. Через `observeTick` можно синхронно проверить мир на нулевом и каждом законченном тике, например снять снимок. Не меняйте мир в обработчике и не сохраняйте ссылку на него. `validateTurn` вызывается перед шагом, в том числе на пустом тике.

Локальная запись требует полномочий `Players`, 2, 4 или 8 мест без ботов и человека на первом месте. Команды выдаёт первый игрок, нумерация сквозная с единицы. Для сетевой партии журнал ведёт сетевой хост. При воспроизведении стандартного журнала карта и стартовый набор ищутся среди установленных по ID и отпечаткам. Для отдельной карты передайте `mapPath`, при необходимости также `setPath`. Собственный формат лобби игры можно связать с `StarJournal.Replay` через свою фабрику мира.

## Кампании

Добавьте путь к файлу каждой кампании в `Match.Campaigns` [настроек мода](../../sandbox/content/isometric/settings/match.yaml). Все пути отсчитываются от корня контента. В [примере](../../sandbox/content/isometric/campaigns/valley/campaign.yaml) заголовки и брифинги используют ключи локализации. Можно писать и обычный текст.

```yaml
Campaign:
  Title: Дорога через долину
  Variables:
    difficulty:
      Title: Сложность
      Default: normal
      Choices: { normal: Обычная, hard: Высокая }
  Missions:
    - Id: ford
      Title: Переправа
      Briefing: Уничтожьте танки за рекой. Сохраните хотя бы один свой.
      Map: isometric/campaigns/valley/ford.yaml
      Headquarters: tank
      Scripts:
        - Path: isometric/campaigns/valley/reserves.yaml
          When: { difficulty: hard }
    - Id: pass
      Title: Два прохода
      Briefing: Обойдите гору и уничтожьте вражеские танки.
      Map: isometric/campaigns/valley/pass.yaml
      Headquarters: tank
```

- Порядок `Missions` задаёт переходы после победы. У миссий должны быть уникальные `Id`. Карта содержит готовую расстановку и от двух до восьми мест. Первый по порядку строкового ID слот принадлежит игроку, остальные играют против него одной стороной. Противник использует обычное боевое поведение юнитов и правила миссии.
- `Headquarters` задаёт тип объекта, потеря последнего экземпляра которого означает поражение. Вместо этого поля можно подключить одно условие победы через `Mechanics` манифеста или `Scripts` миссии.
- Элементы `Scripts` подключают файлы или каталоги [декларативных механик](#собственные-объявления-yaml-и-механики). Все пары в `When` должны совпасть с выбранными значениями. Без `When` сценарий действует всегда. Модуль игры регистрирует допустимые механики до компиляции. Выбранные правила входят в рецепт сохранения.
- В [модуле полигона](../../sandbox/Scenarios/CampaignScenario.cs) правило [Reinforcements](../../sandbox/content/isometric/campaigns/valley/reserves.yaml) на тике `Tick` пытается разместить до `Count` мобильных юнитов `Unit` рядом с первым стартовым объектом типа `From` игрока `Player`. Если объект уничтожен или сменил владельца, подкрепление пропускается.

Для своего хоста загрузите `Campaign.Load(manifest.Files.Read(path))` и создайте `new CampaignRun(campaign, index, variables)`. Индекс начинается с нуля, пропущенные переменные получают значения `Default`. Вызовите `run.Prepare(builder, manifest)` с новым `GameBuilder` и модулями игры. Хост может передать третьим аргументом уже скомпилированную карту выбранной миссии. После `CampaignRun.Won(progress)` запустите `run.Next` в новой сессии, если следующая миссия есть. Повторный запуск текущей миссии использует тот же `PreparedMatch`.

Проверки из корня движка выполняются командами `./tools/dev.sh test --filter=Campaign` и после сборки и импорта проекта `godot --headless --path sandbox -- --verify-campaign`.

## Условия победы

По умолчанию партия бессрочная. Для матча с победой по последнему штабу подключите файл через `Mechanics: [rules/victory.yaml]` в манифесте игры. В самом файле перечислите ID типов, выполняющих роль штаба. Достаточно одного типа.

```yaml
duel:
  LastHeadquarters:
    Types: [headquarters, mobile-headquarters]
```

`GameBuilder.Standard` уже знает `LastHeadquarters`. Конкретное объявление в Mechanics действует на все матчи этого манифеста. Для независимых режимов можно использовать разные манифесты с общими файлами юнитов, карт и настроек. Секция `duel` именует объявление. Она не выбирает карту. Включайте только одно условие за раз. При нескольких условиях, неизвестном типе, отсутствии противника или стартового штаба `Prepare` возвращает `victory.invalid`. Проверки применяются и при `Bind`.

Команда 0 означает самостоятельную сторону для каждого игрока. Одинаковый ненулевой номер объединяет участников. Игрок выбывает при потере последнего завершённого штаба. Союзник может продолжить партию. Захваченный объект принадлежит новому владельцу, фундамент ещё не участвует, мобильная форма учитывается при включении её типа в список. Решение принимается по состоянию после всех замен и появлений на этом тике.

### Собственное условие на C#

В `IGameModule.Register` зарегистрируйте тип настроек и функцию компиляции. Ниже выигрывает сторона, у которой один игрок первым собрал требуемое число роверов. В одном тике могут выиграть несколько противников, тогда движок объявит ничью.

```csharp
game.AddVictoryCondition<RaceOptions>("FirstWave", (context, options) =>
{
    int required = options.Count;
    return new VictoryCondition("willow.first-wave", [context.UnitType(options.Unit)],
        check => check.Count >= required ? VictoryDecision.Victory : VictoryDecision.Continue);
});

public sealed class RaceOptions
{
    [System.ComponentModel.DataAnnotations.Required] public string Unit { get; set; } = "";
    [System.ComponentModel.DataAnnotations.Range(1, 100)] public int Count { get; set; } = 3;
}
```

```yaml
race:
  FirstWave: { Unit: rover, Count: 3 }
```

Регистрация сама по себе не включает правило. Значимые параметры YAML, ID модуля и `RulesVersion` участвуют в проверке рецепта. При изменении алгоритма обновите версию. Строка причины — стабильный ID для локализации в клиенте. Параметр `minimumAtStart` задаёт обязательное число подходящих стартовых объектов у каждого игрока.

Предикат вызывается в порядке ID активных участников. Он получает `VictoryCheck` с тиком, игроком, командой и числом принадлежащих игроку завершённых объектов перечисленных типов. Используйте чистую функцию без изменяемого состояния и ссылок на мир. Скомпилированный предикат могут одновременно использовать несколько миров одного `PreparedMatch`.

- `Continue` оставляет игрока в партии. `Defeat` фиксирует тик его выбывания.
- `Victory` предлагает победу стороны. `Draw` предлагает общую ничью.
- Явная ничья и одновременные заявки разных сторон дают ничью. Иначе выигрывает заявившая победу сторона. При отсутствии заявок выигрывает последняя оставшаяся сторона. Если выбыли все, фиксируется ничья.

### Как прочитать результат

`world.Match` и `frame.Match` содержат неизменяемые `Players` с `EliminatedAt` и текущий `Outcome`. Для партии без условия `Match` равен `null`. При выбывании приходит `WorldEventKind.PlayerEliminated` с номером игрока в `Owner`, при завершении — `WorldEventKind.MatchEnded` с `Outcome`. Для восстановления интерфейса после пропущенного кадра читайте состояние из актуального кадра.

```csharp
var report = match.RunHeadless(5000, commands);
if (report.Outcome is { } result)
{
    if (result.IsDraw) Console.WriteLine("Ничья");
    else if (result.WinningTeam != 0) Console.WriteLine($"Победила команда {result.WinningTeam}");
    else Console.WriteLine($"Победил игрок {result.WinningPlayer}");
    Console.WriteLine($"Тик {result.Tick} · {result.Reason}");
}
```

У `StartLocal` тот же отчёт возвращает `session.Completion`. Достижение лимита тиков без исхода оставляет `Outcome` пустым. После финала доступны кадр, события, отчёт и журнал. Для новой партии запустите тот же `PreparedMatch` заново. Локальная запись и консольный повтор поддерживают финальный тик. В сети итоговый кадр публикуется после подтверждения финального хеша и завершения журнала.

### Сдача и локальный повтор

Для лобби без общего правила победы можно задать один тип штаба через `MatchRequest.Headquarters`. Изометрический полигон читает необязательное поле `headquarters` из [стартового набора](../../sandbox/content/isometric/start-sets/supply.yaml) при наличии противников. Применённый выбор хранится в рецепте. Для нескольких типов используйте `LastHeadquarters` в манифесте.

```csharp
var request = MatchRequest.ForMap(inputs.Map, seed: 1);
if (request.HasOpponents && !game.Declarations.HasVictory)
    request = request with { Headquarters = inputs.StartSet?.Headquarters };
var match = game.Prepare(inputs, request).Require();
using var session = match.StartLocal();
// В обработчике подтверждения сдачи первого игрока
session.Submit(WorldCommand.Surrender());
var report = await session.Completion;
var recording = session.RecordCompletedMatch();
using var replay = new SimulationSession(() => match.CreateWorld(), playback: recording);
var replayReport = await replay.Completion;
```

В интерфейсе проверьте `frame.Match?.CanSurrender == true` и `frame.Match.IsActive(player)`. Для нескольких локальных игроков используйте `SubmitForPlayer`. В сети `StarSession.Submit` назначает отправителя по подключению. У приказа нет поля для выбора проигравшего. Сдача одного участника оставляет его союзников в игре. Выход из сети сохраняет возможность вернуться или передать место боту.

На границе тика оставшиеся объекты выбывшего переходят нейтралам. Движок отменяет производство, стройки и очереди приказов. При одновременной сдаче всех оставшихся сторон получается ничья. `MatchParticipant.Surrendered` отличает сдачу от потери последнего штаба.

`report.Statistics.Players` и `frame.Match.Statistics.Players` доступны после финала. `Commands` учитывает поступившие от активного места приказы до проверки игрового действия, кроме сдачи. `Produced` считает выпущенные юниты и завершённые постройки, `Lost` — уничтоженные объекты, `Captured` — переходы объектов к игроку. Нейтрализация не считается потерей. Счётчики входят в снимок и хеш.

`RecordCompletedMatch()` возвращает запись в памяти. Повтор воспроизводит команды всех мест, включая ботов, проверяет итоговый отчёт перед публикацией и исключает живой ввод. Для нового матча вызовите `match.StartLocal()`. Файловые повторы с перемоткой используют `ReplaySession`.

## Лобби и фракции

Добавьте секцию `Lobby` в один из файлов `Settings` манифеста. В [изометрическом примере](../../sandbox/content/isometric/settings/lobby.yaml) две фракции используют общие рецепты строительства. Вторая меняет [здания и пехоту](../../sandbox/content/isometric/units/buildings/factions.yaml), [старт](../../sandbox/content/isometric/start-sets/classic-supply.yaml) и [профиль ИИ](../../sandbox/content/isometric/ai/skirmish-ai.yaml).

```yaml
Lobby:
  Fog: Hidden
  ColoredRadar: false
  LocalAi: true
  InputDelay: 6
  DefaultFaction: standard
  Factions:
    - { Id: standard, Name: Базовая }
    - Id: classic
      Name: Классика
      StartingSets: { supply: isometric/start-sets/classic-supply.yaml }
      AiProfiles: { combined-arms-skirmish: classic-skirmish }
      Buildings: { barracks: classic-barracks, factory: classic-factory }
      Units: { rifleman: classic-rifleman }
      Requires: { heavy-gunner: factory }
```

`Fog` принимает `Hidden`, `Explored` или `Visible`. `InputDelay` задаёт задержку сетевых команд в тиках от 1 до 16. `LocalAi` включает ИИ при открытии локального лобби. Списки карт и стартовых наборов остаются в `Match.Maps` и `Match.StartingSets`.

Первый слот лобби получает `DefaultFaction`, следующие идут по списку по кругу. Для прямого запуска задайте `Seat.Human(1, start) with { FactionId = "classic" }` или укажите то же поле у `Seat.Bot`. Место без фракции сохраняет общие настройки. Закрытое место и фиксированная карта не принимают фракцию.

| Поле фракции | Как разрешается |
| --- | --- |
| `StartingSets` | Ключ — **ID** выбранного набора. Значение — путь от корня контента к полному набору с кредитами и расстановкой. Без совпадения сохраняется выбранный набор. |
| `AiProfiles` | Ключ — профиль текущей карты с учётом `Match.Maps[].AiProfile`. Значение — другой профиль в том же файле. Явный `Seat.Bot(..., profileId: ...)` имеет приоритет. |
| `Buildings`, `Units` | Исходный ID → тип для владельца. Подстановка действует на старт, строительство, производство и профиль ИИ. Сохраняйте стоимость, длительность и условия выпуска. Для мобильного типа нужен тот же режим полёта. Удобно наследовать исходный тип через `Inherits`. Цепочки замен запрещены. |
| `Requires` | Для нового заказа юнита требуется одно завершённое здание владельца. Указывайте базовые ID. Например, для `heavy-gunner` движок проверит наличие `classic-factory`. Допускается до 64 таких условий на сторону. Принятые заказы завершаются, автоповтор проверяет требование заново. |

`GameBuilder.Build` читает файлы альтернативных стартов. После смены карты или общего набора снова вызовите `LoadMatch`. Если нужны боты, вызовите `WithDefaultBotProfile()` на полученных входных данных. Проверить выбор можно через `inputs.ProfileFor("classic")`. Игра людей и просмотр журнала не требуют загрузки ИИ.

`FactionId = LobbySettings.RandomFaction` разрешается в `Prepare` по seed запроса и ID игрока. Для немедленного розыгрыша в меню есть `Lobby.RollFaction(seed, player)`. В рецепт попадают конкретные ID, отпечатки замен и требований, индивидуального набора и профиля бота. При изменении стартового файла `Bind` вернёт `faction.mismatch`. Перестановка пунктов меню, подписи и графика не влияют на выбор и отпечатки.

В интерфейсе используйте `prepared.Buildings.Resolve(player, unitType)` для индекса продукта и `playerPose.Production.MissingBuilding(unitType)` для подсказки. Результат — индекс недостающего здания или `null`. Это же условие проверяют планировщик и симуляция. Обычные ограничения очереди и улучшений проверяются отдельно. Встроенное условие победы `LastHeadquarters` учитывает фракционные варианты штаба. Собственное правило может получить их через `context.Placement.ProductTypes(type)`.

## Замены и обёртки

| Точка | Замена | Обёртка | Когда вызывается |
| --- | --- | --- | --- |
| Скорость производства | `ReplaceProductionRate` | `DecorateProductionRate` | При сборке игры. Два итоговых значения замораживаются до создания миров |
| Планировщик Skirmish | `ReplaceBot` | `DecorateBot` | Для каждого запуска, игрока и передачи управления отдельно |

У каждого правила допускается одна замена. Затем в порядке подключения модулей применяются обёртки, последняя становится внешней. Модуль может изменить обе точки, каждую один раз. Обращение к стандартному планировщику доступно через `BotContext.CreateStandard()`. Для обёртки используйте полученный экземпляр `next`, чтобы сохранить предыдущие изменения.

Пример правила, которое приостанавливает производство при нехватке энергии и сохраняет действующую скорость при штатном питании.

```csharp
using OpenWarfareRTS.Core.Production;
using OpenWarfareRTS.Game;

sealed class PowerModule : IGameModule
{
    public string Id => "example.power";
    public int RulesVersion => 1;
    public void Register(GameRegistration game) =>
        game.DecorateProductionRate(rate => rate with { LowPower = ProductionRate.Paused });
}
```

Значения `Paused`, `Half` и `Normal` задают 0, 1 и 2 половины тика работы. Состояние очереди и оплату ведёт Gameplay. На каждом тике используются готовые значения. [Проверка из внешнего проекта](../../tests/PackageConsumer/Program.cs) записывает и проигрывает журнал с таким модулем.

Пример обёртки, которая добавляет номер бота к диагностике и передаёт приказы без изменений.

```csharp
using OpenWarfareRTS.AI;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Game;

sealed class BotModule : IGameModule
{
    public string Id => "example.bots";
    public int RulesVersion => 1;
    public void Register(GameRegistration game) =>
        game.DecorateBot((context, next) => new TrackedBot(context.PlayerId, next));

    private sealed class TrackedBot(uint player, ISkirmishPlanner next) : ISkirmishPlanner
    {
        public string Diagnostics => $"P{player} {next.Diagnostics}";
        public WorldCommand[] Plan(SimulationWorld world) => next.Plan(world);
    }
}
```

Планировщику нужны подготовленный профиль Skirmish и допустимые для него старт и маршрут. Выберите `inputs.WithDefaultBotProfile()` и `Seat.Bot` до подготовки. `PreparedMatch.CreateBot` возвращает `ISkirmishPlanner`. В `Plan` читайте мир только на потоке владельца. Возвращайте массив приказов своего игрока на `world.Tick + 1` с номерами от единицы в порядке массива. Движок проверяет эти поля. Диагностику может читать другой поток. При передаче управления `InitialTick` задаёт текущий тик мира.

## Собственные объявления YAML и механики

Добавьте в манифест игры строку `Mechanics: [rules/renewal.yaml]`. Пути отсчитываются от корня контента, как в `Rules`. Эти файлы описывают правила всего матча. Трейты отдельных типов юнитов регистрируются в `Rules` через `AddUnitTrait<T>`.

```yaml
ore:
  Grant: { Amount: 24 }

^periodic:
  Refill@ore: { Every: 250 }

valley:
  Inherits: ^periodic
  Refill@ore: { Grant: ore }
```

Установите `new SupplyModule()` через `AddModule` до `Build`. Пример пополняет все действующие источники каждые 250 тиков. Стандартная экономика ограничивает пополнение вместимостью.

```csharp
using System.ComponentModel.DataAnnotations;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Game;

sealed class GrantOptions
{
    [Required, Range(1, 1000000)] public int Amount { get; set; }
}

sealed class RefillOptions
{
    [Required, Range(1, 60000)] public int Every { get; set; }
    [Required] public string Grant { get; set; } = "";
}

sealed class SupplyModule : IGameModule
{
    public string Id => "example.supply";
    public int RulesVersion => 1;

    public void Register(GameRegistration game)
    {
        game.AddDeclaration<GrantOptions>("Grant");
        game.AddMechanic<RefillOptions>("Refill", static (context, rule) =>
            new Refill(rule.Every, context.Declarations.Get<GrantOptions>(rule.Grant, "Grant").Amount));
    }

    private sealed class Refill(int every, int amount) : IGameMechanic
    {
        private readonly List<SupplySourcePose> _sources = [];
        private int _elapsed;

        public void Advance(GameplayTick tick)
        {
            if (++_elapsed < every) return;
            _elapsed = 0;
            tick.CopySupplySources(_sources);
            foreach (var mine in _sources) tick.ReplenishSupply(mine.Id, amount);
        }

        public void WriteState(BinaryWriter writer) => writer.Write(_elapsed);
        public void ReadState(BinaryReader reader)
        {
            _elapsed = reader.ReadInt32();
            if (_elapsed < 0 || _elapsed >= every) throw new InvalidDataException("Invalid refill timer.");
        }
    }
}
```

### Контракт автора модуля

- `AddDeclaration<T>` регистрирует данные. `game.Declarations.Get<T>("ore", "Grant")` возвращает новую копию. `AddMechanic<T>` дополнительно регистрирует фабрику для каждого конкретного экземпляра. Имена общие для всех модулей игры. Допускаются несколько ключей одного типа с разными суффиксами `@имя`.
- `Build` проверяет типы, имена полей, наследование, атрибуты DataAnnotations и `IValidateContent` из DeclarativeContent. Классу параметров нужен открытый конструктор без аргументов и свойства с чтением и записью. Поддерживаются строки, bool, int, конечные double, enum, массивы, словари со строковыми ключами и вложенные параметры. Для редактора сохраните `game.Declarations.Schema().ToJsonString()` в файл JSON Schema.
- При каждом `CreateWorld` фабрика получает новые параметры, ID определения, полный ключ и план расстановки. Ссылки на другие записи и типы юнитов разрешайте здесь через `Declarations.Get<T>` и `context.UnitType(id)`. `context.Placement.InitialActors` перечисляет ID, владельцев и типы в порядке появления. Фабрика должна вернуть новый объект. Конструкторы, проверки и фабрики должны быть детерминированными и обходиться без файлов, времени, Godot и общей изменяемой памяти.
- В пределах каждой фазы экземпляры вызываются по ID модуля, затем ID определения, затем полному ключу в порядке `StringComparer.Ordinal`. `GameplayTick` и его события действительны только во время вызова. Закончите чтение событий до операции, способной добавить событие.
- `WriteState` формирует одни и те же байты для хеша и снимка. Сохраняйте только изменяемое игровое состояние. Буфер источников в примере заполняется заново. `ReadState` должен проверить и прочитать свою секцию полностью. Общий предел всех секций с длинами и счётчиком составляет 1 МиБ. При изменении кода или формата состояния увеличивайте `RulesVersion`.
- Для каждого модуля с конкретными записями в рецепт входит одно правило `mechanics`. SHA-256 учитывает ID, полные ключи, роль и итоговые значения со значениями по умолчанию. Все конкретные объявления данных входят в хеш, даже если на них нет ссылок. Шаблоны сами по себе, комментарии, пути и порядок ключей его не меняют. Порядок элементов массивов значим.

В OpenWarfareSDK3D сцена `Reinforcements.tscn` демонстрирует две волны и восстановление между ними. В HyperverseFrontierWarfare локальный режим `--skirmish-ai --renewable-supply` показывает отдельные данные о ресурсе и правило пополнения. Для запуска таких манифестов нужен хост с установленными модулями игры. Стандартный CLI не загружает пользовательские сборки.

## Трейты юнитов и фазы тика

Трейт может задавать параметры типа юнита или создавать экземпляр с собственным состоянием для каждой сущности. Оба варианта используют одну схему YAML. Например, чтобы включить пополнение только для отдельных шахт, добавьте к обычному описанию юнитов в `Rules` производный тип.

```yaml
deep-mine:
  Inherits: mine
  Renewable: { Grant: ore }
```

В примере ниже `GrantOptions` и объявление `ore` взяты из предыдущего раздела. Замените регистрацию `Refill` в `SupplyModule.Register` следующим кодом.

```csharp
game.AddUnitTrait<RenewableOptions>("Renewable", requires: ["Supply"]);
game.AddMechanic<RefillOptions>("Refill",
    GameplayPhase.BeforeSupply | GameplayPhase.AfterProduction,
    static (context, rule) => new SelectiveRefill(context, rule.Every));
```

Поскольку залежь теперь выбирает шахта, удалите свойство `Grant` из `RefillOptions` и поле `Grant` из `Refill@ore`. В `Mechanics` оставьте `ore` и конкретное правило `valley: { Refill: { Every: 250 } }`.

```csharp
sealed class RenewableOptions
{
    [Required] public string Grant { get; set; } = "";
}

sealed class SelectiveRefill : IGameMechanic
{
    private readonly int _every;
    private readonly int[] _grant;
    private readonly List<SupplySourcePose> _mines = [];

    public SelectiveRefill(MechanicContext context, int every)
    {
        _every = every;
        _grant = new int[context.Placement.Map.Catalog.Units.Count];
        for (int type = 0; type < _grant.Length; type++)
            if (context.Traits.TryGet<RenewableOptions>(type, "Renewable", out var trait))
                _grant[type] = context.Declarations.Get<GrantOptions>(trait.Grant, "Grant").Amount;
    }

    public void Advance(GameplayTick tick)
    {
        if (tick.Tick % _every != 0) return;
        if (tick.Phase == GameplayPhase.BeforeSupply)
        {
            tick.CopySupplySources(_mines);
            return;
        }
        foreach (var mine in _mines)
        {
            int amount = Math.Min(_grant[mine.UnitType], mine.Capacity - mine.Amount);
            if (amount > 0) tick.ReplenishSupply(mine.Id, amount);
        }
        _mines.Clear();
    }

    // Снимок возможен только между тиками, когда список уже пуст.
    public void WriteState(BinaryWriter writer) { }
    public void ReadState(BinaryReader reader) { }
}
```

В [UnitTraits](../OpenWarfareRTS.Content/Catalogs/UnitTraits.cs) доступны `Get<T>(type, key)`, `TryGet<T>` и `All<T>(type)`. Ключ содержит суффикс экземпляра, например `Relay@east`. Для нескольких экземпляров укажите `multiple: true` при регистрации. Имена в `requires` проверяются после наследования на том же типе юнита. Зарезервированные и занятые имена, включая встроенные, отклоняются. Для схемы редактора используйте `game.Catalog.Traits.Schema()`.

Каждое чтение создаёт отдельные параметры. При создании механики сохраните нужные значения в таблице по индексу типа. В тике можно получить текущий индекс через `tick.TryGetUnitType(entity, out int type)`. Вариант здоровья на карте наследует трейты базового типа. Метод `Keys()` перечисляет пары индекса типа и полного ключа без создания параметров.

| Фаза | Момент вызова |
| --- | --- |
| `AfterCommands` | Приказы приняты, начинается обновление мира |
| `AfterMovement` | Завершены движение, полёт и транзит, до обновления обзора и боя |
| `AfterCombat` | Завершены бой и развёртывание, до обслуживания и строительства |
| `BeforeSupply` | После строительства, до погрузки, дохода и производства |
| `AfterProduction` | После производства и появления эскорта, до обновления представления |
| `EndOfTick` | После обновления представления, перед заключительным пересчётом обзора |

Оператор `|` объединяет фазы. Один экземпляр вызывается по одному разу в каждой выбранной фазе, а состояние пишется один раз на снимок. У `AddMechanic` фаза по умолчанию — `EndOfTick`. У трейта с фабрикой фазы по умолчанию отключены. Создание объектов и запуск превращений доступны только в двух последних фазах, что можно проверить через `tick.CanSpawnOrTransform`. Поле `tick.Events` охватывает события с начала тика. При чтении в нескольких фазах учитывайте уже обработанные события.

## Состояние трейта на сущность

Для независимого расписания каждой шахты оставьте в `Mechanics` объявление `ore`, уберите `Refill` и его шаблон. В `Rules` остаётся `deep-mine` из предыдущего примера. В `SupplyModule.Register` после регистрации `Grant` добавьте фабрику и увеличьте `RulesVersion`.

```csharp
game.AddUnitTrait<RenewableOptions>("Renewable", static (context, options) =>
{
    int amount = context.Declarations.Get<GrantOptions>(options.Grant, "Grant").Amount;
    return () => new MineTimer(amount);
}, GameplayPhase.AfterProduction, requires: ["Supply"]);
```

```csharp
sealed class MineTimer(int amount) : IUnitTrait
{
    private long _next;

    public void OnSpawned(UnitActor self, long tick) => _next = tick + 250;

    public void Advance(UnitActor self, GameplayTick tick)
    {
        if (tick.Tick < _next) return;
        tick.ReplenishSupply(self.Id, amount);
        _next = tick.Tick + 250;
    }

    public void WriteState(BinaryWriter writer) => writer.Write(_next);

    public void ReadState(BinaryReader reader)
    {
        _next = reader.ReadInt64();
        if (_next < 250) throw new InvalidDataException("Invalid refill tick.");
    }
}
```

Движок вызывает внешний делегат один раз для каждого типа юнита и полного ключа при создании мира. Здесь можно разрешить ссылки через `context.ResolveUnit(id)`, `context.Declarations` и `context.Traits`. Захваченные параметры общие для всех экземпляров данного типа, используйте их только для чтения. Внутренний делегат должен каждый раз возвращать новый объект. Два ключа `Relay@east` и `Relay@west` на одном юните получают два экземпляра.

[Контракт IUnitTrait](../OpenWarfareRTS.Gameplay/Simulation/UnitTraits.cs) передаёт `UnitActor` с доменным ID, индексом типа и текущим владельцем.

| Событие | Поведение |
| --- | --- |
| Стартовая расстановка, производство, стройка или другое появление | `OnSpawned` получает тик появления. Для стартовых юнитов это 0 |
| Захват или возврат нейтральному владельцу | Экземпляр сохраняется. `OnOwnerChanged` получает предыдущего владельца, в `self.Owner` уже новый |
| Подписанная фаза | Сначала `Advance` трейтов по возрастанию `EntityId`, затем по ID модуля и полному ключу в порядке Ordinal. После них вызываются механики матча |
| Превращение | Новый ID и новый объект. `OnTransformed` получает прежнюю сущность и старый экземпляр с тем же модулем и полным ключом либо `null`. По умолчанию вызывает `OnSpawned`. Для переноса скопируйте нужные поля. Затем старые экземпляры получают `OnRemoved` с причиной `Transformed` |
| Смерть или обычное удаление | `OnRemoved` с причиной `Destroyed` или `Removed`. Закрытие мира и загрузка снимка не являются игровым удалением |
| Восстановление | После проверки стартового мира движок создаёт свежие экземпляры, читает их секции через `ReadState` и вызывает `OnRestored` с восстановленными владельцем и тиком для пересборки производных данных |

Именованное превращение можно зарегистрировать через `game.AddTransformation(new("deploy", "crawler", "station"))` и запустить через `tick.TryTransform(self.Id, "deploy")`. Типы должны быть определены в каталоге. При смене типа переносите только значения, ссылки на старые объекты не сохраняйте.

Состав участников фиксируется в начале каждой фазы. Созданный во время вызова объект доступен сразу через `tick.TryGetTrait<MineTimer>(id, "Renewable", out var timer)`, а первый `Advance` возможен со следующей подписанной фазы. Пользуйтесь экземпляром только в пределах вызова. Для чтения отдельной шахты доступен `tick.TryGetSupplySource(id, out var mine)`.

`WriteState` без побочных эффектов задаёт одни и те же байты для хеша и снимка. Бюджет на все трейты одной сущности вместе с префиксами длины — 1 МиБ, на весь снимок — 64 МиБ. Каждая секция изолирована. Проверяйте диапазоны и полностью читайте секцию. Восстановление проверяет совпадение итогового хеша. При проверке начального хеша фабрика мира создаёт обычную стартовую расстановку с `OnSpawned`. Загрузка сохранённых сущностей затем проходит без повторных игровых событий.

Параметры конкретных трейтов входят в отпечаток каталога. Правило `traits` в рецепте дополнительно учитывает наличие поведения, подписанные фазы и именованные превращения модуля. У механик фазы входят в правило `mechanics`. Изменение фазы, версии или параметров делает старый рецепт несовместимым. Неиспользуемые регистрации трейтов не влияют на идентичность матча. При изменении кода или формата состояния увеличивайте `RulesVersion`.

В OpenWarfareSDK3D каждый `WaveRelay` хранит число отправленных волн и тик следующей попытки. В HyperverseFrontierWarfare каждый `Renewable` хранит свой лимит циклов и расписание, а свободное место между `BeforeSupply` и `AfterProduction` запоминает только до конца тика.

## Приказы, действия и кнопки

[GameRegistration](UnitActions.cs) связывает команду с полным ключом трейта, например `WaveRelay` или `Signal@east`. Чтобы дать действие новому типу, добавьте этот трейт в `Rules` либо унаследуйте его. Движок учитывает варианты типов карты. Состояние обработчика остаётся у конкретной сущности.

- `AddUnitAction<T>` выполняет мгновенное действие в фазе приёма команд, сохраняя текущий приказ и очередь. Обработчик получает трейт и `UnitActionContext` с тиком, исполнителем, его позицией, точкой назначения и целью. Верните `false` до изменения состояния, если действие недопустимо.
- `AddOrder<T>` занимает обычный слот приказа. Поддерживает очередь с Shift, замену, прерывание и продолжение из снимка. `start` вызывается при активации, включая выход из очереди. Проверьте условия до изменения движения или трейта. При отказе верните `false`. `advance` вызывается в штатной фазе приказов. Через [OrderExecution](../OpenWarfareRTS.Gameplay/Orders/OrderExecution.cs) доступны `TryMove`, `Halt`, `TryGetTarget`, `SetPhase` и `Complete`. Во время обновления `StartedTick` показывает начало текущего приказа. Для отменяемых таймеров удобно считать прошедшее время от него.
- `AddActionButton` добавляет к команде локальные подпись, иконку, клавишу, курсор и порядок показа. Без кнопки команду могут подавать сценарий, бот или собственный интерфейс.

Пример регистрации для модуля с трейтом `Beacon`. Для этого фрагмента нужны пространства имён `OpenWarfareRTS.Core`, `OpenWarfareRTS.Core.Orders` и `OpenWarfareRTS.Game`.

```csharp
sealed class BeaconOptions { public int ChargeTicks { get; set; } = 25; }

sealed class Beacon(int delay) : IUnitTrait
{
    public bool Charged { get; private set; }

    public void AdvanceCharge(OrderExecution actor)
    {
        actor.SetPhase(OrderPhase.Waiting);
        if (actor.Tick - actor.StartedTick < delay) return;
        Charged = true;
        actor.Emit(BeaconModule.Ready, actor.Tick - actor.StartedTick);
        actor.Complete();
    }

    public bool Discharge()
    {
        if (!Charged) return false;
        Charged = false;
        return true;
    }

    public void WriteState(BinaryWriter writer) => writer.Write(Charged);
    public void ReadState(BinaryReader reader) => Charged = reader.ReadBoolean();
}

sealed class BeaconModule : IGameModule
{
    public static readonly SimulationEvent<long> Ready = new("beacon.ready");
    public static readonly TraitView<bool> Charge = new("beacon.charged");
    public string Id => "example.beacon";
    public int RulesVersion => 1;

    public void Register(GameRegistration game)
    {
        game.AddUnitTrait<BeaconOptions>("Beacon", (_, options) => () => new Beacon(options.ChargeTicks));
        game.AddEvent(Ready);
        game.AddTraitView<Beacon, bool>(Charge, "Beacon", static (state, _, _) => state.Charged);
        game.AddOrder<Beacon>("beacon.charge", "Beacon", UnitActionTarget.None,
            static (_, actor) => actor.Halt(), static (state, actor) => state.AdvanceCharge(actor),
            static (state, _) => !state.Charged);
        game.AddUnitAction<Beacon>("beacon.reset", "Beacon", UnitActionTarget.None,
            static (state, _) => state.Discharge(), static (state, _) => state.Charged);
        game.AddActionButton(new("beacon.charge", "Зарядить", null, "C", "", Order: 1));
        game.AddActionButton(new("beacon.reset", "Сбросить", null, "J", "", Order: 2));
    }
}
```

Добавьте `Beacon: { ChargeTicks: 30 }` в определение юнита. В матче для игрока 1 можно передать приказ напрямую.

```csharp
var action = new UnitAction(UnitActionKind.Custom, new EntitySet([actorId]),
    Queued: true, Action: "beacon.charge");
session.SubmitForPlayer(1, SimulationSession.ToCommand(action));
```

Для цели `UnitActionTarget.Point` заполните `Position`, для `Entity` — `Target` с ID наблюдаемого объекта. Для `None` оставьте оба поля пустыми. Контакты радара не поддерживаются. Для мгновенных действий очередь запрещена. При ограничении команд игроками движок отвергает всю группу, если хотя бы один получатель чужой. Затем каждый исполнитель проверяет свой трейт и доступность. Приказ на объект повторно проверяет цель при активации и прекращается при её потере.

Функция `ready` получает трейт и текущий тик. Она должна быть детерминированной и без побочных эффектов, поскольку вызывается при публикации кадров и при исполнении. В `match.Actions.ForType(type)` находятся видимые кнопки по порядку показа. Метод `button.IsReady(pose)` проверяет бит в кадре. Слот соответствует сортировке ID команд внутри типа, не порядку кнопок. На одном типе поддерживается до 64 пользовательских действий и приказов суммарно. В фильтрованных кадрах готовность видна только владельцу.

Клиент, журнал и сеть используют `CommandKind.Custom` с именем в `Action`. ID должен быть уникальным, состоять из латинских букв, цифр, точки, дефиса и подчёркивания, максимум 96 символов. Снимок хранит индекс действия в поле `UnitOrder.Ability` для `UnitActionKind.Custom`. В правило `traits` входят ID активных команд, привязки к трейтам, вид цели и признак длительного приказа. При изменении кода обновите `RulesVersion`. Оформление кнопок не влияет на хеш мира, рецепт или журнал.

[Панель Godot](../OpenWarfareRTS.Godot/README.md#кнопки-действий) подключается к любой сцене. В SDK3D выберите ретранслятор в `Reinforcements.tscn` и нажмите C. В Hyperverse запустите `--skirmish-ai --renewable-supply`, выберите свою шахту и нажмите J. [Проверки контрактов](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.Actions.cs) показывают работу с очередью, снимком, правами и туманом войны.

## События и данные трейтов в кадре

У маяка выше два канала. `Ready` сообщает о завершении зарядки один раз, а `Charge` позволяет узнать состояние при выборе маяка в любой момент. Оба канала регистрируются в [GameRegistration](SimulationOutputs.cs). Имя уникально внутри своего вида каналов. Для значения подходит любой тип `unmanaged`, например `readonly record struct RelayStatus(int Sent, int Total, long NextTick)`. Используйте игровые ID вместо ссылок, локализуйте текст в интерфейсе.

```csharp
uint player = 1;
while (session.TryReadEvent(out var raw))
    if (raw.ForViewer(player) is { } e && e.TryGet(BeaconModule.Ready, out var duration))
        Console.WriteLine($"Маяк {e.Entity.Value} заряжен за {duration} тиков");

using var frame = session.Frames.AcquireLatest(player);
if (frame != null && frame.TryGetTraitView(BeaconModule.Charge, actorId, out var charged))
    Console.WriteLine(charged ? "Готов" : "Разряжен");
```

**Доставка.** В `GameplayTick` вызывайте `tick.Emit(channel, self.Id, value)` до удаления источника. В обработчиках приказа и действия `actor.Emit(channel, value)` сам подставляет исполнителя. Отправляйте событие после проверки команды. Контексты доступны только внутри синхронного вызова. В preview.12 `UnitActionContext` стал `readonly ref struct`, его нельзя сохранять или создавать вручную.

Событие `WorldEventKind.Custom` с полем `CustomId` сохраняет тик, ID, позицию, тип и владельца источника. Оно доступно в `tick.Events` следующему обработчику и приходит в общей очереди сессии даже при пропуске публикации. Завершайте чтение span перед добавлением событий. Если интерфейс обрабатывает несколько каналов, раздавайте события в одном цикле чтения очереди.

**Кадр.** `AddTraitView<TTrait, T>` принимает полный ключ, включая суффикс вроде `Signal@east`. Функция получает экземпляр трейта, `UnitActor` и тик. Она должна только читать состояние. Движок может пропустить её вызов или запросить кадр повторно. Для массового чтения `frame.TraitViews(channel)` возвращает упорядоченный по ID `ReadOnlySpan<TraitSample<T>>`. Для выборки по ID доступен `TryGetTraitView`. Отсутствие значения отличается от `default(T)`. Читайте позы и данные из одного lease до `Dispose`.

**Видимость.** Для игрока используйте и `AcquireLatest(player)`, и `raw.ForViewer(player)`. Без аргумента кадр содержит полные данные, как и исходная очередь событий. Такой доступ подходит для диагностики и локального управления всеми сторонами. `frame.Viewer` сохраняет переданный ID и на открытой карте.

| OutputAudience | Доступ |
| --- | --- |
| Owner | По умолчанию. Только владелец, даже без тумана войны |
| Visible | Игроки, которым доступны состояния видимой модели. Для события доступ определяется при отправке, для проекции — при публикации |
| Global | Только общедоступные события без источника через `tick.Emit(channel, value)` |

Фильтр применяется ко всему значению. Движок не проверяет ID других объектов внутри пользовательской структуры. Разделяйте общедоступные и приватные данные по каналам.

События и кадры пересоздаются в каждой симуляции. Форматы рецепта, снимка, журнала и сетевых команд прежние. Восстановление возвращает актуальные данные трейтов без старых уведомлений. В хеш входит состояние из `WriteState`. Если обработка событий меняет игровые решения, увеличьте `RulesVersion` соответствующих модулей. [Проверки](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.Outputs.cs) охватывают туман, ограничения сенсоров, восстановление, занятые буферы и срок жизни данных.

## Режимы ввода и цели

[ActionInput](InputModes.cs) обслуживает один локальный экран. Выберите способ регистрации по задаче.

- Для обычной команды с кнопкой достаточно указать `UnitActionTarget.Point` или `Entity`. Первая берёт точку на поверхности, вторая выбирает наблюдаемую сущность. Кнопка с `None` срабатывает сразу.
- `AddTargetSelector(id, select)` уточняет цель. Функция вызывается при наведении и повторно при подтверждении. Верните одну точку или один ID. `TargetChoice.Reject("Причина")` оставит режим открытым.
- `AddInputMode(id, create)` даёт команде собственный экземпляр `IInputMode` на каждую активацию. Метод `Preview` вычисляет цель без побочных эффектов. В `Confirm` можно запомнить промежуточный выбор и вернуть `new InputResult(null, Continue: true)`. Для отправки исходного приказа верните `new InputResult(context.CustomAction(choice))`. При замене, выходе или отмене вызывается `Dispose`.
- `AddInputMode(button, traitKey, target, create)` добавляет инструмент к полному ключу трейта с состоянием. Он не занимает слот симуляции. Верните существующий `UnitAction` с нужными получателями. Например, в Hyperverse игрок выбирает шахту, а затем грузовик. Команду `harvest` получает грузовик, шахта становится целью.

Для зарегистрированного приказа на точку можно привязать цель к центру клетки. Для курсора укажите зарегистрированный ID в кнопке или оставьте пустую строку для стандартного оформления.

```csharp
game.AddActionButton(new("survey.visit", "Осмотреть", null, "V", "survey.pin"));
game.AddTargetSelector("survey.visit", static context =>
{
    if (context.Hit.Point is not { } point) return TargetChoice.Reject("Укажите клетку");
    var grid = context.Frame.Grid ?? context.Map.Grid;
    var center = grid.Center(grid.CellAt(point));
    return new(center with { Elevation = grid.SurfaceElevationAt(center) });
});
```

Хост передаёт в `Begin` игрока, кнопку и готовых получателей. Если вернулась команда, её можно сразу подать в сессию. Пока `Active`, вызывайте `Refresh` с текущим выделением. При потере получателя, смене владельца, недоступности приказа или откате тика режим закрывается. Добавление юнитов в выделение не меняет зафиксированную группу. Shift при активации или подтверждении действует для приказов и инструментов с `queueable: true`.

Передайте в `Preview` и `Confirm` свежий `TargetHit`. Он может содержать точку и объект под указателем одновременно. При тумане войны используйте `AcquireLatest(player)`. Обработчик видит только объекты из `frame.Poses`. Точка должна лежать внутри карты. Эти ограничения применяются и к результату выбора. Кадр и связанные с ним данные доступны лишь в пределах вызова. Между шагами сохраняйте ID и координаты.

Итоговый приказ проходит обычную проверку в симуляции. Правила исполнения должны работать и при подаче команд из ИИ или журнала. Режимы, курсоры, подсказки и промежуточный выбор в рецепт и снимок не входят. [Адаптер Godot](../OpenWarfareRTS.Godot/README.md#режимы-ввода-и-курсоры) отвечает за отрисовку и передачу команд.

## Контекстные приказы и горячие клавиши

[GameRegistration](ContextOrders.cs) позволяет назначить ПКМ и сочетание клавиш без создания кнопки или режима выбора цели. Оба обработчика возвращают существующий `UnitAction` или `null`, если ввод следует передать дальше. Пример добавляет перемещение по Ctrl+ПКМ и Ctrl+V. Хост передаёт точку под указателем при обоих жестах.

```csharp
static UnitAction? MoveHere(OrderContext context)
{
    if (context.Selection.IsEmpty || context.Hit.Point is not { } point) return null;
    return new(UnitActionKind.Move, new EntitySet(context.Selection.ToArray()), point, Queued: context.Shift);
}

game.AddContextOrder("survey.move", static c =>
    (c.Modifiers & ~InputModifiers.Shift) == InputModifiers.Ctrl ? MoveHere(c) : null,
    priority: 10, cursor: "survey.pin", hint: "Переместить сюда");
game.AddHotkey("survey.quick", MoveHere);
```

- Курсор `survey.pin` из [примера Godot](../OpenWarfareRTS.Godot/README.md#режимы-ввода-и-курсоры) регистрируется отдельно. Без `cursor` действует штатное оформление хоста.
- Для ПКМ методы вызываются от большего `priority` к меньшему. При равенстве первым идёт меньший ID по `StringComparer.Ordinal`. Первый допустимый приказ завершает поиск. Наведение и нажатие вычисляют результат независимо, поэтому обработчик должен быть чистым.
- Для переназначаемого действия объявите `survey.quick` в [клиентском YAML](../../docs/player-settings.md) и вызовите `ActionInput.ResolveShortcut` с ID из активного профиля и текущими модификаторами.
- В старой перегрузке с `Hotkey` укажите имя физической клавиши и точный набор флагов `Shift`, `Ctrl`, `Alt`, `Meta`. Регистр букв не важен. Ctrl+Shift+V требует своей регистрации. Каждое сочетание и каждый ID обработчика должны быть уникальны. Клавиша видимой кнопки расширения зарезервирована также с Shift. Сочетания, занятые самой сценой, определяет хост.
- `OrderContext.Selection` содержит выделенные ID из текущего наблюдения. При наличии чужого или пропавшего юнита весь запрос отклоняется. Для ПКМ нужны выделение и попадание. Горячая клавиша может работать без них. Через `TryGetPose` можно найти видимого получателя вне выделения. В Hyperverse игрок выделяет шахту, а приказ получает грузовик.
- `ActionInput.ResolveContextOrder`, `ResolveShortcut` и `ResolveHotkey` пропускают ввод во время активного режима. Используйте кадр текущего игрока. Получатели проверяются по владельцу, цель по видимости и границам карты. Для `Custom` дополнительно проверяются форма цели, готовность и поддержка очереди. Исполнение по-прежнему проверяет симуляция.

В своих обработчиках используйте `context.Frame` и `context.Selection` только до возврата из вызова. В журнал идут обычные команды. Смена сочетаний или приоритета не требует изменения `RulesVersion`.

## Расширения интерфейса

В [PreparedMatch.Presentation](Presentation.cs) доступны упорядоченные описания виджетов и привязки эффектов к событиям. У виджетов и эффектов отдельные пространства ID. После регистрации всех модулей сборщик проверяет наличие и тип каждого пользовательского канала. Добавление или перестановка виджетов и эффектов сохраняет идентичность матча. Их фабрики выполняет хост на потоке сцены. Для собственного адаптера можно определить наследников `WidgetBinding` и `EffectBinding`.

[Пример Godot](../OpenWarfareRTS.Godot/README.md#виджеты-и-визуальные-эффекты) показывает регистрацию собственного `Control`, всплывающего числа и подключение к сессии. Если игра также запускается в headless, регистрируйте Godot-оформление в отдельном модуле клиента. Каналы событий и проекции трейтов остаются в игровом модуле.

## Сохранение локального матча

`StartLocal` возвращает `LocalMatchSession`. Для ручной записи вызовите `await session.SaveAsync(path)`. Для автоматической передавайте последний опубликованный тик в `TryAutosaveAsync(path, tick, 120L * session.Match.Recipe.TickRate)`. Вызывайте этот метод вне аренды кадра. При занятой записи или до истечения интервала метод вернёт `false`. Ручному и автоматическому сохранениям дайте разные пути.

`CaptureAsync()` возвращает независимый `LocalMatchSave`. Можно использовать `Write()` и `Read(bytes)` для собственного хранилища. Запрос выполняется на потоке симуляции между тиками, включая паузу. В журнал входят команды с начала матча, в очередь ввода — принятые до границы копирования приказы. Команды, поступившие позже, останутся только в текущей партии. Запись недоступна после финала и при фиксированном `EndTick`.

```csharp
static async Task<LocalMatchSession> LoadAsync(
    GameDefinition game, MatchInputs inputs, string path)
{
    var save = await Task.Run(() => LocalMatchSave.ReadFile(path));
    var match = game.Bind(inputs, save.Recipe).Require();
    var next = match.ResumeLocal(save, new(StartPaused: true));
    try
    {
        await next.Ready;
        return next;
    }
    catch
    {
        next.Dispose();
        throw;
    }
}
```

Используйте входные данные той же карты со стартовым набором и всеми записанными профилями ботов. Если уже есть `PreparedMatch` с тем же рецептом, вызовите `ResumeLocal` на нём. Дождитесь `Ready`, затем переключите хост на новую сессию, освободите предыдущую и снимите паузу через `SetPlayback(1, false)`. Новый журнал содержит историю до загрузки, поэтому доступен повтор всей партии.

Для своего бота реализуйте `OpenWarfareRTS.AI.ISavableSkirmishPlanner`. Фабрика получает `InitialTick` из записи. `WriteState(BinaryWriter, SimulationWorld)` читает состояние между тиками без изменения мира и планировщика. `ReadState(BinaryReader, SimulationWorld)` восстанавливает его целиком в новом экземпляре на том же тике. Используйте стабильные идентификаторы сущностей и собственный положительный `StateVersion`. Декоратор должен также сохранить состояние вложенного планировщика и учесть его версию. При изменении поведения обновите `RulesVersion` модуля. Несовместимая версия прервёт загрузку до публикации первого кадра. Отсутствие контракта вызовет `NotSupportedException` при сохранении. [Пример планировщика и проверка отказа](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.cs).

## Совместимость

- `GameDefinition.Rules` показывает установленные правила. В `MatchRecipe.Rules` входят применённые правила в порядке композиции. Настройки запуска уже разрешены в поля рецепта. Для партии без ботов цепочка планировщика пропускается.
- Без фракций рецепт сохраняет исходные байты v1 либо использует v2 для дополнительных правил. Фракции без индивидуальных стартов используют v3. Если хотя бы одному месту назначен собственный набор, рецепт использует v4. Читайте `recipe.Version`. Версии транспортного конверта и журнала прежние. Старый клиент не прочитает v2.
- Увеличивайте `RulesVersion` при изменении поведения. Для производства записываются обе разрешённые скорости на каждом шаге. Для параметризованной фабрики ИИ передайте `parameters` в стабильном порядке, до 128 печатных ASCII-символов, например SHA-256 настроек. Имя сборки и код замыкания автоматически не хешируются.
- Максимум 32 регистрации правил на рецепт, общий лимит 16 КиБ. Хеш мира учитывает цепочку производства, объявления, состав и состояние трейтов, состояние механик. При несовпадении `Bind` возвращает `rules.mismatch`. Для проигрывания готовых приказов планировщик не требуется. Запуск живого бота проверяет цепочку, профиль и версию политики.
- [Тесты контракта](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.cs) проверяют регистрацию, реальные очереди, передачу управления, повтор и несовместимые версии. [Проверки жизненного цикла](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.UnitTraits.cs) охватывают захват, замену, удаление, восстановление и лимит состояния. Команда для запуска — `./tools/dev.sh test --filter='Game modules'`.

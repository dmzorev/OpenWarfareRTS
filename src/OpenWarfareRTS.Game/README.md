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

## Лобби и фракции

Добавьте секцию `Lobby` в один из файлов `Settings` манифеста. В [изометрическом примере](../../sandbox/content/isometric/settings/lobby.yaml) две фракции используют общие рецепты строительства. Вторая выбирает собственные [типы зданий](../../sandbox/content/isometric/units/buildings/factions.yaml) с отдельными моделями.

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
      Buildings: { barracks: classic-barracks, factory: classic-factory }
```

`Fog` принимает `Hidden`, `Explored` или `Visible`. `InputDelay` задаёт задержку сетевых команд в тиках от 1 до 16. `LocalAi` включает ИИ при открытии локального лобби. Списки карт и стартовых наборов остаются в `Match.Maps` и `Match.StartingSets`.

В лобби первый слот получает `DefaultFaction`, следующие идут по списку по кругу. Для прямого запуска укажите `Seat.Human(1, start) with { FactionId = "classic" }` или задайте то же поле у `Seat.Bot`. Место без фракции использует исходные типы зданий. Закрытое место и фиксированная карта не принимают фракцию.

Ключ `Buildings` связывает базовый тип с типом той же стоимости, длительности и условий строительства. Оба типа должны существовать в каталоге. Укажите модель через `Presentation.Model` у производного здания с `Inherits`. Цепочки замен запрещены. Движок применяет выбор к стартовым зданиям, площадкам инженеров, очередям и профилю ИИ. Для предпросмотра используйте `prepared.Buildings.Resolve(player, unitType)`. В рецепт входят ID фракции и отпечаток замен. Подписи, описания и графика не участвуют в этом отпечатке.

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

## Совместимость

- `GameDefinition.Rules` показывает установленные правила. В `MatchRecipe.Rules` входят применённые правила в порядке композиции. Настройки запуска уже разрешены в поля рецепта. Для партии без ботов цепочка планировщика пропускается.
- Без фракций рецепт сохраняет исходные байты v1 либо использует v2 для дополнительных правил. При выборе фракций правила входят в v3. Читайте `recipe.Version`. Версии транспортного конверта и журнала прежние. Старый клиент не прочитает v2.
- Увеличивайте `RulesVersion` при изменении поведения. Для производства записываются обе разрешённые скорости на каждом шаге. Для параметризованной фабрики ИИ передайте `parameters` в стабильном порядке, до 128 печатных ASCII-символов, например SHA-256 настроек. Имя сборки и код замыкания автоматически не хешируются.
- Максимум 32 регистрации правил на рецепт, общий лимит 16 КиБ. Хеш мира учитывает цепочку производства, объявления, состав и состояние трейтов, состояние механик. При несовпадении `Bind` возвращает `rules.mismatch`. Для проигрывания готовых приказов планировщик не требуется. Запуск живого бота проверяет цепочку, профиль и версию политики.
- [Тесты контракта](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.cs) проверяют регистрацию, реальные очереди, передачу управления, повтор и несовместимые версии. [Проверки жизненного цикла](../../tests/OpenWarfareRTS.Tests/GameModuleChecks.UnitTraits.cs) охватывают захват, замену, удаление, восстановление и лимит состояния. Команда для запуска — `./tools/dev.sh test --filter='Game modules'`.

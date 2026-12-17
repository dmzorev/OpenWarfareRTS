# Проверки после этапа 15

16 декабря 2026 года · macOS arm64 · .NET SDK 10.0.400 · Godot .NET 4.7.2 · OpenWarfare `e2d001a9`

[Выводы по этапам](../research/release-1.0/status-after-15.md) · [Что исправлять первым](../research/release-1.0/roadmap.md)

## Движок и полигоны

Запуски из корня движка с `NuGetAudit=false`. Результаты отдельных интеграций и фильтра не прибавлены повторно к общему числу тестов.

| Запуск через `./tools/dev.sh` | Результат |
| --- | --- |
| `test --filter='Game modules' --verbose` | Прошли 24 проверки |
| `test --all --verbose` | Прошли 688 проверок OpenWarfare RTS, 103 сетевые и 20 DeclarativeContent. Всего 811 |
| `verify-sdk` | Собраны локальные пакеты `0.1.0-preview.15`, выполнен [внешний пример с журналом](../../tests/PackageConsumer/Program.cs), проверена сборка Godot-потребителей |
| `verify-menu` | Выбор карт и мест, боты, закрытые места, настройки, язык, клавиши и испытание производства 34/34 |
| `verify3d` | Встроенная партия, управление и повтор, ИИ на тике 650, проверка движения |
| `verify-map3d` | Пересборка Ridge Pass, Ridge Foothills, Stone Gates и River Bend, общие данные двух Ridge, [сверка с headless и проверка ИИ](../../tools/dev_maps.py) |
| `verify-replay` | Запись сетевого матча. Godot проверил паузу, шаг, скорость, перемотку в обе стороны, POV, запрет приказов и итоговый хеш. CLI дошёл до тика 107 с 14 объектами |
| `verify-network --reconnect` | Два TLS-клиента, старт, разрыв, возврат через кнопку, смена эпохи, продолжение и повтор |

### Потребители движка

Проверены временные копии внешних проектов без исходных кэшей Godot. Указан `OpenWarfareRoot` для контрольного CLI. Для обоих 3D-проектов установлены `OpenWarfareVersion=0.1.0-preview.15` и отдельный пустой кэш NuGet с локальными источниками пакетов и зависимостей.

- `OpenWarfareSDK/verify.sh` с проектной ссылкой. На тике 8 хеш совпал с CLI, шесть юнитов, перемещены четыре.
- `OpenWarfareSDK3D/verify.sh`. Main, Alternate, Outposts и Hills совпали с CLI на тике 8. Reinforcements отдельно прошла в Godot, включая подкрепления и снимок.
- `HyperverseFrontierWarfare` на `a264739`, `tools/verify.sh`. Четыре карты совпали с CLI. Прошли базовая партия, управление и повтор, ИИ с обычным и возобновляемым снабжением, Stone Gates с повтором на тике 1100, выбор карты и возврат. Godot сообщил о двух оставшихся объектах ObjectDB при выходе. Причина не установлена. Отдельное предупреждение о `InvalidKey` ожидаемо, его вызывает `tools/VerifyFrontend.gd`.
- `HyperverseFrontierWarfare/tools/verify-network.sh`. Хост и гость прошли Stone Gates и River Bend. Это проверяет штатный сетевой сценарий. Команды расширений с возобновляемым снабжением проверены локально.

Все эти проверки Godot выполнялись без окна. Визуальная оценка, экспорт для разных ОС, установка из публичного источника и обновление с предыдущей версии SDK в этот прогон не входили.

## Перепроверка исходных условий этапа 0

[Пример с переименованием набора](../research/release-1.0/evidence.md) повторён на текущем Debug headless. За 100 тиков в обоих запусках с `--skirmish-ai` получены 15 объектов, одна команда, одинаковый хеш `D9F0EAA2D00D1D92673F23075DCAA0BADD61E967C9B14FF27EF94FBC71263113`. Путь через Game с `custom` и морской маршрут с профилем `naval-skirmish` проверяются в [LocalMatchChecks](../../tests/OpenWarfareRTS.Tests/LocalMatchChecks.cs). [GameCompositionChecks](../../tests/OpenWarfareRTS.Tests/GameCompositionChecks.cs) включает переопределение частоты на 30 Гц.

### Диагностический запуск

[Сбой от 14 декабря](../research/release-1.0/evidence.md#сбой-общего-навигационного-примера) сохранился. Release headless без явного мода читает 98 определений. Запуск с `--navigation --workers=1 --ticks=64` проходит при `--count=5`. При 6 и 10 000 выходит с кодом 1 до начала движения, `Initial terrain does not permit stopping`. [Сценарий](../../sandbox/Scenarios/NavigationScenario.cs) фильтрует типы по подвижности, полёту и размерам, затем циклически размещает их на одном грунте. Совместимость с грунтом в фильтре не проверяется. Это отдельная проблема от проходимости после старта.

В [руководстве](../development.md#сравнение-прогонов-и-замеры) для сравнения запусков теперь указан фиксированный каталог `--mod=res://content/test/isometric/game.yaml`. Прошли `headless` на 10 000 объектов и 64 тика, `benchmark` на 10 000 и 128 тиков, Godot с `--verify-simulation` на 100 и 8 тиков. Это обход для измерений. Для закрытия исходного условия нужен регрессионный тест с актуальным каталогом.

## Пробы границ API

### Манифест игры с расширением

Из корня движка при соседнем SDK3D выполнена команда

```sh
./tools/dev.sh headless --mod="$PWD/../OpenWarfareSDK3D/content/reinforcements.yaml" --map=maps/willow.yaml --ticks=8
```

Код возврата 1. Диагностика указывает `rules/relay.yaml:3:14 [relay-rover.WaveRelay]`, неизвестный трейт. Стандартный хост не регистрирует `WillowModule`. Пример в Godot регистрирует его до `Build`. Передача пути к YAML сама по себе не подключает код.

### Подготовка проб C#

Использована временная копия [PackageConsumer](../../tests/PackageConsumer/Program.cs) с пакетами preview.15. Оставить начало программы до первого `if (match.Recipe.Version …)` и класс `PowerModule`. Удалить `Mechanics: [clock.yaml]` и регистрацию `game.AddMechanic<CounterOptions>`, чтобы отключить проверку заранее заданной последовательности активации. Остальные объявления, настройки, два человека и `Local: true` сохранить. Подставить приведённые ниже пробы до объявления классов.

Контрольное сравнение с заменой `Signal.Increment` с 2 на 7 изменило `ContentFingerprint`. Повторное связывание старого рецепта с новой игрой вернуло `rules.mismatch`. Передача старых входов новой игре для `Prepare` или `Bind` с её собственным рецептом дала `content.mismatch`. Здесь защита сработала.

### Выход из режима ввода

Добавить в `PowerModule.Register` две регистрации

```csharp
game.AddInputMode(new("pick", "Pick", null, "K", ""), "Signal",
    UnitActionTarget.Entity, () => new ProbeMode());
game.AddHotkey("badkey", static _ => ProbeMode.Order());
```

Для одного и того же кадра выбрать видимый объект 1. Модуль при подтверждении намеренно подменяет цель отсутствующим объектом 999.

```csharp
using var world = match.CreateWorld();
var frames = new FrameExchange();
frames.TryPublish(world);
using var view = frames.AcquireLatest(1)!;
using var input = new ActionInput(match);
var button = match.Actions.ForType(0).Single(c => c.IsLocal);
input.Begin(1, button, new([new(1)]));
Console.WriteLine(input.Confirm(view, 1, new(Entity: new(1))) != null);
Console.WriteLine(input.ResolveShortcut(view, 1, [new(1)], "badkey", default) != null);

internal sealed class ProbeMode : IInputMode
{
    public TargetChoice Preview(TargetContext context) => context.DefaultTarget;
    public static UnitAction Order() => new(UnitActionKind.Follow, new([new(1)]), Target: new(999));
    public InputResult Confirm(TargetContext context, TargetChoice choice) => new(Order());
}
```

Получены `True` и `False`. [Confirm](../../src/OpenWarfareRTS.Game/InputModes.cs) выдал команду. [ResolveShortcut](../../src/OpenWarfareRTS.Game/ContextOrders.cs) отфильтровал тот же ответ. В мир команду не отправляли. Для регрессионного теста ожидаются два отказа.

### Рецепт и документ лобби

Вставить этот фрагмент перед классами и до любых других проб. Размер относится к приведённому примеру с отключённым Counter.

```csharp
var request = MatchDocument.Request(options, inputs.Map);
foreach (int n in new[] { 15000, 15300, 15329, 15330 })
{
    var seats = request.Seats.ToArray();
    seats[0] = seats[0] with { WorldName = new string('x', n) };
    var prepared = game.Prepare(inputs, request with { Seats = seats }).Require();
    try
    {
        Console.WriteLine(prepared.Recipe.Write().Length);
        var text = new MatchDocument(options, prepared.Recipe).Write();
        Console.WriteLine(System.Text.Encoding.UTF8.GetByteCount(text));
        MatchDocument.Read(text);
    }
    catch (InvalidDataException e) { Console.WriteLine(e.Message); }
}
```

| Длина имени ASCII | Prepare | Размер рецепта, байт | Документ v6 |
| ---: | --- | ---: | --- |
| 15 000 | Успех | 16 055 | 16 138, прочитан |
| 15 300 | Успех | 16 355 | Превышение лимита при записи документа |
| 15 329 | Успех | 16 384 | Превышение лимита при записи документа |
| 15 330 | Успех | Ошибка записи рецепта | До документа не дошли |

Оба формата ограничены 16 384 байтами, в оболочке есть служебные поля. Это синтетический способ воспроизвести границу публичного API. В обычном меню имя такой длины не проверялось.

Дополнительная проба с обычными именами и `request with { Authority = CommandAuthority.LocalSandbox }`. Подготовка успешна, `new MatchDocument(options, prepared.Recipe).Write()` вернул 1 166 байт. `MatchDocument.Read` отверг собственную запись с сообщением `Invalid lobby authority, layout or map kind.`. Правило чтения допускает только `Players`. Нужна проверка на стороне создания документа.

## Проходимость

Повторены [исходные сценарии](../research/release-1.0/evidence.md#проходимость). Для каждого использован Release, 1 280 тиков при 25 Гц. Суммируются поля `members` и `arrived` групп, простой — максимум `maxStallTicks` среди групп. Это сравнение результата движения, замеры скорости выполнения в выводы не включены.

| Сценарий | Прибыло без дополнительного флага | Макс. простой, тиков | С `--navigation-local-admission` | Макс. простой, тиков |
| --- | ---: | ---: | ---: | ---: |
| `base-clear` | 32/32 | 128 | 32/32 | 128 |
| `base-bypass` | 0/32 | 1 227 | 32/32 | 140 |
| `bridge-head-on` | 0/80 | 1 212 | 73/80 | 469 |
| `map-bridge-head-on` | 78/80 | 368 | Флаг не поддерживается | — |

```sh
dotnet build tools/OpenWarfareRTS.Headless -c Release
export DOTNET_TieredCompilation=0
cli=tools/OpenWarfareRTS.Headless/bin/Release/net10.0/OpenWarfareRTS.Headless.dll
for scenario in base-clear base-bypass bridge-head-on map-bridge-head-on; do
  for mode in standard admission; do
    set -- --benchmark --navigation-local="$scenario"
    if [ "$mode" = admission ]; then
      [ "$scenario" = map-bridge-head-on ] && continue
      set -- "$@" --navigation-local-admission
    fi
    dotnet "$cli" "$@" --workers=1
    dotnet "$cli" "$@" --workers=4 --reverse-jobs
  done
done
```

В каждой из семи пар совпал итоговый `stateHash` между одним исполнителем и четырьмя в обратном порядке задач. Разные политики могут менять хеш. Картовый мост имеет собственную организацию прохода, поэтому его строка служит ориентиром для [стенда](../../tools/OpenWarfareRTS.Headless/LocalNavigationBenchmark.cs).

**Контроль на 4 000 тиках.** При повторе с `--ticks=4000 --workers=1` без флага в `base-bypass` и `bridge-head-on` по-прежнему никто не прибыл. Максимальный простой вырос до 3 947 и 3 932 тиков соответственно. С регулированием на базе дошли 32/32 к тику 616, на встречном мосту 80/80 к тику 1 546. Картовый мост дал 80/80 к тику 1 680. В этих трёх успешных случаях оставшиеся на тике 1 280 юниты завершили движение. Сравнение времени последнего прибытия не изолирует стоимость алгоритма на картах с разным устройством.

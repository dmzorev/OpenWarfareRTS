# Сборка и проверки OpenWarfare RTS

## Окружение

Установите .NET SDK 10.0.105 или более новый patch той же feature band и Godot 4.7.2 .NET. Скрипт для macOS и Linux использует Bash, для Windows нужен PowerShell 7.3 или новее (`pwsh`). Для сквозных проверок и команд сборки карт нужен Python 3.9+. Для `verify-wan --netem` нужен Docker с Linux-контейнерами. Первый запуск восстанавливает зависимости из NuGet. [Версия SDK](../global.json) · [Версия Godot SDK](../sandbox/OpenWarfareRTS.Sandbox.csproj).

На Windows для запуска игры, редактора и проверок с Godot задайте `OPENRTS_GODOT` полным путём к исполняемому файлу Godot .NET из распакованного архива. Сохраните оригинальные имена файлов. Скрипт использует соседний `*_console.exe`, если он есть. Команды `build` и `test` запускаются без этой переменной.

На macOS и Linux скрипт использует `OPENRTS_GODOT` или ищет Godot в `PATH` под именами `godot-mono`, `godot4-mono`, `godot` или `godot4`. На macOS скрипт также ищет соседний `Godot_mono.app` и приложения Godot в `/Applications` и `~/Applications`.

При работе с локальным NuGet feed задайте `OPENRTS_NUGET_SOURCE`. Godot SDK должен быть доступен SDK resolver через NuGet или локальный кэш `.packages`.

## Команды разработки

```sh
./tools/dev.sh build
./tools/dev.sh test
./tools/dev.sh headless --mod=isometric
./tools/dev.sh verify
./tools/dev.sh editor
./tools/dev.sh run
```

В PowerShell на Windows используются те же команды и аргументы.

```powershell
$env:OPENRTS_GODOT = 'C:\Tools\Godot\Godot_v4.7.2-stable_mono_win64.exe'
pwsh -File .\tools\dev.ps1 build
pwsh -File .\tools\dev.ps1 test
pwsh -File .\tools\dev.ps1 run --buildings
pwsh -File .\tools\dev.ps1 scene-map-pack 'C:\Temp\openrts.pck'
```

- `test` собирает решение и запускает три исполняемых проекта проверок. Используйте эту команду для запуска набора целиком.
- `verify` проверяет импорт библиотеки, контент, движение, навигацию и воспроизводимость в двух хостах. `run` и `verify` импортируют ресурсы Godot после сборки.
- `headless` запускает симуляцию без Godot. `run` открывает игровой sandbox, а `editor` — его проект в Godot. [Полигоны и сценарии](sandbox.md) · [Проверка сборки карт](map-authoring.md#сборка-локальный-запуск-и-повтор).

## Стабильный тестовый контент

`sandbox/content/test` — замороженный снимок правил, карт и стартовых наборов для unit-тестов и быстрых headless-прогонов. Он не меняется вместе с игровым контентом. Unit-тесты читают его через `TestContent`, а проверки самих игровых манифестов — через `LiveContent`. Пересобрать снимок осознанно:

```sh
python3 tools/update_test_content.py
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=24
./tools/dev.sh headless --mod=res://content/test/isometric/game.yaml --showcase --ticks=1
```

[Решение 055](decisions/055-test-content-snapshot.md) · [Проверка](verification/055-test-content.md).

## Сравнение прогонов и замеры

```sh
./tools/dev.sh headless --simulate --count=10000 --ticks=64
./tools/dev.sh run --verify-simulation --count=10000 --ticks=64
./tools/dev.sh run --navigation --workers=4
./tools/dev.sh headless --navigation --workers=1 --count=10000 --ticks=64
./tools/dev.sh headless --production --ticks=160
./tools/dev.sh run --verify-actions
./tools/dev.sh benchmark --count=10000 --ticks=128
./tools/dev.sh benchmark --navigation --workers=4 --count=10000 --ticks=128
./tools/dev.sh benchmark --size-benchmark --count=10000 --ticks=128 --workers=1
```

`benchmark` собирает Release headless. Основной замер охватывает `World.Step` без публикации кадров и графики. Команда устанавливает `DOTNET_TieredCompilation=0`, чтобы исключить смену уровня JIT в коротком опыте. [Отчёты о проверках и замерах](verification/).

## Игровой манифест и ресурсы

Режимы объявлены в [sandbox/content/mods.yaml](../sandbox/content/mods.yaml). `Default: isometric` выбирает основной режим; `--mod=isometric` и `--mod=topdown` принимают идентификаторы оттуда, а явный путь остаётся для лабораторий и карт. Манифесты режимов подключают общие файлы из [common](../sandbox/content/common/) и только свои определения из [isometric](../sandbox/content/isometric/) или [topdown](../sandbox/content/topdown/). Источники и пути `Match` разрешаются от корня `sandbox/content`. [Контракт манифеста](decisions/035-game-manifest.md) · [План параметров](research/game-configuration/README.md).

Игровые определения лежат в каталогах [units](../sandbox/content/common/units/) и [weapons](../sandbox/content/common/weapons/). Представление настраивается через [models](../sandbox/content/common/models/) и [effects.yaml](../sandbox/content/common/effects/effects.yaml). Ресурсы SpriteFrames и Texture2D находятся в [sandbox/resources](../sandbox/resources/). [Семантика представления](decisions/007-presentation.md) · [Источники графики](assets/README.md).

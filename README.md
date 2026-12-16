# OpenWarfare RTS

OpenWarfare RTS — движок для desktop RTS на C# с независимой симуляцией и адаптером Godot .NET. Ядро предоставляет фиксированный тик, команды и ECS, а готовые модули добавляют навигацию, бой, способности и производство. 2D- и 3D-полигоны показывают, как собрать игру из этих компонентов. Движок распространяется под [MIT](LICENSE).

Оригинальная игровая графика из перечня ассетов доступна по CC BY 4.0 с указанием Dmitry Zorev и OpenWarfareRTS. [Лицензия ассетов, пример атрибуции и границы применения](ASSET-LICENSE.md).

При переходе с OpenRTS обновите пути к проектам, имена сборок и пространства имён с `OpenRTS.*` на `OpenWarfareRTS.*`. Например, `OpenWarfareRTS.Content` находится в `src/OpenWarfareRTS.Content`.

Симуляция работает с наземным миром 2.5D. Godot отвечает за сцену, ввод и отображение, а headless-хост запускает те же игровые правила без графики. Цель по масштабу — большие карты и от 10 000 объектов. Движение, бой, поиск путей и отображение измеряются отдельно.

## Быстрый старт

Понадобятся Bash на macOS и Linux или PowerShell 7.3+ на Windows, а также .NET SDK 10.0.400 или совместимая более новая версия 10.0. Для графического запуска и редактора нужен Godot 4.7.2 .NET. [Настройка окружения](docs/development.md#окружение).

Команды для macOS и Linux.

```bash
./tools/dev.sh run                 # Изометрический режим по умолчанию
./tools/dev.sh run --mod=topdown   # Демонстрационный мод с видом сверху
./tools/dev.sh headless --mod=topdown  # Симуляция без Godot
./tools/dev.sh editor    # Редактор карт Godot
./tools/dev.sh test      # Основные тесты и вспомогательные для затронутых модулей
./tools/dev.sh test --all
```

Команды для Windows.

```powershell
$env:OPENRTS_GODOT = 'C:\Tools\Godot\Godot_v4.7.2-stable_mono_win64.exe'
pwsh -File .\tools\dev.ps1 run
pwsh -File .\tools\dev.ps1 test
```

## Документация

- [Расширения на C#](src/OpenWarfareRTS.Game/README.md) — свои варианты запуска, правила производства и планировщики ИИ.
- [Подключение движка к своей игре на Godot .NET](src/OpenWarfareRTS.Godot/README.md) — локальные пакеты, первый матч и общие скрипты.
- [Создание и запуск карт](docs/map-authoring.md) — YAML, сцены Godot, компиляция и проверка.
- [Игровые полигоны](docs/sandbox.md) — управление, Skirmish с ИИ и примеры 2D и 3D.
- [Сборка и проверки](docs/development.md) — окружение, сквозные проверки и замеры.
- [Сеть и повторы](src/OpenWarfareRTS.Network/README.md) — сетевые матчи и диагностика.
- [Архитектура](docs/architecture.md) · [План разработки](docs/plan.md) · [Оглавление документации](docs/README.md).

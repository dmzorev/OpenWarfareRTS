# Сборка и проверки OpenWarfare RTS

## Окружение

Установите .NET SDK 10.0.400 или совместимая более новая версия 10.0 и Godot 4.7.2 .NET. Скрипт для macOS и Linux использует Bash, для Windows нужен PowerShell 7.3 или новее (`pwsh`). Для выбора тестов, сквозных проверок и команд сборки карт нужен Python 3.9+. Для `verify-wan --netem` нужен Docker с Linux-контейнерами. Первый запуск восстанавливает зависимости из NuGet. [Версия SDK](../global.json) · [Версия Godot SDK](../sandbox/OpenWarfareRTS.Sandbox.csproj).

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

- `test` собирает решение и запускает основные .NET-проверки. По изменениям в рабочем дереве Git он добавляет вспомогательные наборы навигации и сети. Учитываются изменения в индексе, незакоммиченные изменения и новые файлы. С чистым деревом запускается основной набор.
- `verify-sdk` собирает пакеты в `artifacts/packages`, проверяет локальную сессию и повтор из пакетов и компилирует отдельный проект Godot без исходников движка. [Подключение к своей игре](../src/OpenWarfareRTS.Godot/README.md).
- `verify` запускает все .NET-проверки и сверяет контент и воспроизводимость в headless и Godot. `run` и `verify` импортируют ресурсы Godot после сборки.
- `headless` запускает симуляцию без Godot. `run` открывает игровой sandbox, а `editor` — его проект в Godot. [Полигоны и сценарии](sandbox.md) · [Проверка сборки карт](map-authoring.md#сборка-локальный-запуск-и-повтор).

Быстрые проверки маршрутов, столкновений и детерминизма входят в основной набор. Вспомогательная навигация включает локальные сценарии, массовые прогоны на 1 000 и 10 000 юнитов и проверку больших карт. Основные сетевые проверки покрывают кодек и очереди пакетов, вспомогательные запускают TLS, реплеи, каталог матчей и сценарии WAN. Изменения общих зависимостей могут добавить оба набора.

Аргументы одинаковы у `dev.sh` и `dev.ps1`. Для первого прогона после локальной правки используйте `--filter`. Он собирает проект тестов движка и его зависимости. `--module` собирает проект выбранного набора, а сетевой набор также собирает сервис каталога матчей. Остальные режимы собирают решение.

Для правки Markdown достаточно проверить затронутые ссылки. Для YAML или ассетов выберите проверку соответствующего загрузчика, импорта или полигона.

| Команда | Что запускает |
| --- | --- |
| `test --main` | Только основные проверки |
| `test --module=navigation` | Вспомогательная навигация |
| `test --module=network` | Вспомогательные сетевые проверки |
| `test --base=origin/main` | Основные и затронутые вспомогательные проверки, включая коммиты ветки от общей базы с `origin/main` |
| `test --all` | Все .NET-проверки |
| `test --filter='Core definition rejects'` | Проверки движка с указанной подстрокой в названии, без учёта регистра. Пустой фильтр или отсутствие совпадений дают ошибку |
| `test --verbose` | Добавляет имена успешных проверок к итогам, длительности и сообщениям об ошибках. Работает с любым режимом |

## Локальный Warfare-MCP

Для автоматизации `sandbox3d` соберите Stone Gates и зарегистрируйте stdio-сервер Codex из корня репозитория.

```sh
./tools/dev.sh map-build3d res://content/maps/stone-gates/StoneGates.tscn
codex mcp add warfare -- python3 "$PWD/tools/warfare_mcp.py" -- \
  --map=res://artifacts/maps/stone-gates.scenemap.json --fog=visible
```

При подключении launcher запускает отдельный Godot с `--warfare-mcp=<локальный сокет>`. На macOS по умолчанию работает встроенный графический режим без отдельного окна и активации приложения. Для обычного окна с мышью и клавиатурой добавьте `--windowed` перед разделителем `--`. Для запуска без графики укажите `--headless`. На Linux выберите один из этих вариантов явно. Завершение stdio-сессии закрывает запущенную игру.

Флаг `--project` выбирает другой каталог с `project.godot`. Launcher получает список инструментов и ресурсов у запущенной игры. [Регистрация инструментов и данных в SDK](../src/OpenWarfareRTS.Godot/README.md#расширение-warfare-mcp-из-игры)

В новой сессии Codex вызовите `match_status`, найдите `match-engineer` через `list_units` и передайте его ID в `select_unit`. Для Stone Gates отправьте `move_selected` с координатами клетки `79, 44`, передайте полученный `sequence` в `wait_for_arrival` и вызовите `capture_frame`. Координаты клеток начинаются с нуля. Кадр и журнал запуска сохраняются в `sandbox3d/artifacts/warfare-mcp`.

### Локальный сетевой smoke

```sh
./tools/dev.sh verify-directory --debug-network-smoke
```

Для запуска того же сценария через Codex после сборки и импорта ресурсов зарегистрируйте отдельный профиль и в новой сессии вызовите `network_smoke`.

```sh
codex mcp add warfare-network -- python3 "$PWD/tools/warfare_mcp.py" --debug-network-smoke
```

Сценарий запускает два изометрических клиента без окон и временный каталог на `127.0.0.1`. Оба клиента используют флаг `--debug-network-smoke=<каталог артефактов>` и пароль этого прогона. Гость должен увидеть запись в браузере каталога и войти из неё. Отчёт `report.json` содержит этапы, итоговый тик и хеш, а рядом сохраняются журналы обоих клиентов. При запуске из терминала можно передать пустой каталог через `--output`. На Windows тот же сценарий запускает `pwsh -File .\tools\dev.ps1 verify-directory --debug-network-smoke`. [План Warfare-MCP](research/warfare-mcp/roadmap.md)

### LAN smoke на двух машинах

На обеих машинах в одной IPv4 подсети соберите одну ревизию `sandbox` и импортируйте ресурсы Godot .NET. Из корня каждого checkout выполните команды ниже, подставив путь к исполняемому файлу Godot.

```sh
dotnet build sandbox/OpenWarfareRTS.Sandbox.csproj
godot-mono --headless --editor --path sandbox --import
```

#### Гость через debug API игры

Создайте общий токен командой `python3 -c 'import secrets; print(secrets.token_hex(32))'` и сохраните его локально на обеих машинах в файле вне репозитория, доступном вашему пользователю. На гостевой машине запустите `sandbox` из Debug-сборки, указав LAN-адрес гостя и порт API.

```sh
OPENRTS_LAN_API_TOKEN="$(cat /path/to/lan-smoke.token)" \
  godot-mono --headless --path sandbox -- --debug-lan-api=192.168.1.21:17776
```

В PowerShell загрузите токен через `$env:OPENRTS_LAN_API_TOKEN = (Get-Content -Raw 'C:\path\lan-smoke.token').Trim()` и запустите Godot с теми же аргументами. В строке `OPENRTS_LAN_API_READY` гость печатает адрес и отпечаток TLS-сертификата `SHA256`. Возьмите отпечаток из консоли гостя и внесите его в локальный `lan-smoke.json` на хосте. После перезапуска гостя обновите отпечаток. Поле `token_file` указывает на файл токена на хосте и допускает путь относительно `lan-smoke.json`.

```json
{
  "host_address": "192.168.1.20",
  "match_port": 17775,
  "guest": {
    "api": "192.168.1.21:17776",
    "cert_sha256": "<отпечаток из OPENRTS_LAN_API_READY>",
    "token_file": "lan-smoke.token"
  }
}
```

Координатор подключается к TCP-порту API гостя и сверяет отпечаток до отправки токена. API запускает один headless-прогон за раз и возвращает его лог и журнал. Гость использует встроенный API игры, поэтому SSH, Python и отдельная сессия Codex на нём не нужны. API доступен только в Debug-сборке при явном запуске с `--debug-lan-api`.

#### Гость через SSH

При использовании SSH задайте в `guest` алиас и команду запуска Python-воркера. Вход должен работать без интерактивного запроса. На Windows в команде можно указать `py -3` и путь к checkout гостя. Для нестандартной установки Godot добавьте `--godot <путь>` к команде на соответствующей машине.

```json
{
  "host_address": "192.168.1.20",
  "match_port": 17775,
  "guest": {
    "ssh": "warfare-guest",
    "command": "python3 /srv/OpenWarfare/tools/verify_lan_smoke.py --worker"
  }
}
```

#### Запуск сценария

Обоим вариантам нужны UDP broadcast до порта `17774` хоста и доступ гостя к игровому TCP-порту `match_port`. Если этого поля нет, координатор выбирает свободный TCP-порт. Адрес TCP-сервера гость получает из результата LAN-поиска. Оба игровых процесса запускаются без окон с `--debug-network-smoke` и `--debug-lan-run`. Debug-лобби использует отдельный UDP-порт и профиль подключения. Обычный и debug-клиенты отклоняются при входе в матч другого профиля.

```sh
python3 tools/verify_lan_smoke.py --inventory /path/to/lan-smoke.json
codex mcp add warfare-lan -- python3 "$PWD/tools/warfare_mcp.py" --debug-lan-inventory /path/to/lan-smoke.json
```

В новой сессии Codex вызовите `network_lan_smoke` без аргументов. `report.json` содержит машины, транспорт гостя, этапы обоих клиентов, ID матча, карту, итоговый тик и хеш. Рядом сохраняются журналы для реплея и диагностики. Для локальной проверки API запустите его на том же компьютере и добавьте `--local-api` к команде Python с инвентарём. Для локальной проверки LAN без API используйте `python3 tools/verify_lan_smoke.py --local-guest <LAN IPv4>`. Оба прогона используют UDP-обнаружение и помечаются как `single-machine`.

## Стабильный тестовый контент

`sandbox/content/test` — замороженный снимок правил, карт и стартовых наборов для unit-тестов и быстрых headless-прогонов. Он не меняется вместе с игровым контентом. Unit-тесты читают его через `TestContent`, а проверки самих игровых манифестов — через `LiveContent`. Команда ниже обновляет только каталоги. Карты из `test/maps` обновляются отдельно.

```sh
python3 tools/update_test_content.py
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=24
./tools/dev.sh headless --mod=res://content/test/isometric/game.yaml --showcase --ticks=1
```

[Решение 055](decisions/055-test-content-snapshot.md) · [Проверка](verification/055-test-content.md).

## Сравнение прогонов и замеры

Для `--navigation` ниже выбран фиксированный изометрический каталог. [С этапа 16](verification/stage-16.md) стенд принимает и смешанный каталог по умолчанию, отбирая подходящие наземные типы. Сравнивайте результаты с одним и тем же каталогом.

```sh
./tools/dev.sh headless --simulate --count=10000 --ticks=64
./tools/dev.sh run --verify-simulation --count=10000 --ticks=64
./tools/dev.sh run --mod=res://content/test/isometric/game.yaml --navigation --workers=4
./tools/dev.sh headless --mod=res://content/test/isometric/game.yaml --navigation --workers=1 --count=10000 --ticks=64
./tools/dev.sh headless --production --ticks=160
./tools/dev.sh run --verify-actions
./tools/dev.sh benchmark --count=10000 --ticks=128
./tools/dev.sh benchmark --mod=res://content/test/isometric/game.yaml --navigation --workers=4 --count=10000 --ticks=128
./tools/dev.sh benchmark --size-benchmark --count=10000 --ticks=128 --workers=1
```

`benchmark` собирает Release headless. Основной замер охватывает `World.Step` без публикации кадров и графики. Команда устанавливает `DOTNET_TieredCompilation=0`, чтобы исключить смену уровня JIT в коротком опыте. [Отчёты о проверках и замерах](verification/).

Опциональный L2 включается через `GameplayMechanics.UseGlobalRoutes`. На полигоне `--navigation` его включает `--navigation-l2` в Godot и Headless. Headless также принимает флаг для запуска карты. Сравнение гоняет одинаковые штатные команды в двух мирах. Параметр `--ticks` меняет горизонт, `=case` выбирает один сценарий.

```sh
./tools/dev.sh run --mod=res://content/test/isometric/game.yaml --navigation --navigation-l2 --workers=4
./tools/dev.sh benchmark --navigation-l2-compare --workers=4
./tools/dev.sh benchmark --navigation-l2-compare=group-wall-256 --workers=1 --reverse-jobs
```

[Условия и результаты сравнения L2](verification/072-navigation-l2-live.md).

### Просадки навигации у базы

```sh
./tools/dev.sh benchmark --navigation-battle
./tools/dev.sh benchmark --navigation-battle=unreachable
./tools/dev.sh benchmark --navigation-battle=skirmish --workers=4
```

Быстрый прогон использует штатный изометрический контент и три карты 72 × 72 клетки. В `unreachable` по 100 юнитов с каждой стороны начинают преследование через непроходимую полосу. В `crowd` по 400 юнитов сходятся на открытой карте. В `detour` по 100 юнитов действуют у стены с обходом. Отдельный `skirmish` запускает штатную карту с ботом и добавляет 144 стрелков игроку. На тике 4001 живые стрелки из этой группы получают приказ атаки с движением к базе. Прогон заканчивается на тике 5000.

Для каждого случая строка `OPENRTS_NAVIGATION_BATTLE` показывает P95 по фазам, самый медленный тик и число тиков за пределами бюджета. Тик с групповым приказом вынесен в `AttackOrder`. `DestinationMs` измеряет разрешение наземных целей в `SetTarget`. `NavigationMs` включает построение полей и движение, поэтому `FieldBuildMs` входит в это время. Планирование ИИ, бой, публикация кадра, фильтрация для игрока и финальное хеширование измеряются отдельно. Первый тик с вычислением начального хеша исключён. Отображение в Godot в замер не входит.

Для проверки исправления сравнивайте одинаковые случаи при одинаковом числе воркеров. Смотрите время, число запросов к точкам назначения, построенные поля и локальные поиски. Бюджет используется для подсчёта медленных тиков, выход процесса от длительности тика не зависит. Для проверки детерминизма быстрых случаев сравните `StateHash` на `--workers=4` и `--workers=1 --reverse-jobs` при одинаковом `ContentFingerprint`.

## Игровой манифест и ресурсы

Режимы объявлены в [sandbox/content/mods.yaml](../sandbox/content/mods.yaml). `Default: isometric` выбирает основной режим; `--mod=isometric` и `--mod=topdown` принимают идентификаторы оттуда, а явный путь остаётся для лабораторий и карт. У каждого режима свой каталог определений в [isometric](../sandbox/content/isometric/) или [topdown](../sandbox/content/topdown/). Общие настройки лежат в [common/settings](../sandbox/content/common/settings/). Источники и пути `Match` разрешаются от корня `sandbox/content`. [Контракт манифеста](decisions/035-game-manifest.md) · [План параметров](research/game-configuration/README.md).

Игровые определения лежат в каталогах [units](../sandbox/content/isometric/units/) и [weapons](../sandbox/content/isometric/weapons/). Представление настраивается через [models](../sandbox/content/isometric/models/) и [effects](../sandbox/content/isometric/effects/). Ресурсы SpriteFrames и Texture2D находятся в [sandbox/resources](../sandbox/resources/). [Семантика представления](decisions/007-presentation.md) · [Источники графики](assets/README.md).

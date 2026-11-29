# 054. Режимы контента и `mods.yaml`

Дата: 26 ноября 2026 года. Статус: реализовано.

Каталог `sandbox/content` разделён по владельцу данных:

```text
sandbox/content/
  mods.yaml          # установленные режимы и режим по умолчанию
  common/            # правила, оружие, модели, эффекты, карты, наборы старта, ИИ
  isometric/         # изометрические переопределения, модели, match, presentation
  topdown/           # прежние переопределения, модели, match, набор старта
  labs/              # диагностические манифесты и ramp-определения
  scene-maps/        # опубликованные scene-map bundles
```

`common` не является режимом. `isometric` и `topdown` зависят только от `common` и собственной директории; перекрёстных ссылок между режимами нет. Это проверяет Configuration check по фактическим источникам манифестов.

## Объявления режимов

```yaml
Version: 1
Title: OpenWarfare RTS Sandbox
Default: isometric
Mods:
  isometric:
    Title: Изометрия
    Description: Основной режим.
    Manifest: isometric/game.yaml
  topdown:
    Title: Сверху
    Description: Прежний режим.
    Manifest: topdown/game.yaml
```

`ModCatalog` строго проверяет поля, ID, непустой список, нормализованный путь манифеста, наличие каждого файла и то, что `Default` объявлен. ID режима состоит из букв, цифр, `-` и `_`.

## Корень путей

Пути `Rules`, `Terrain`, `Weapons`, `Models`, `Icons`, `Effects`, `Settings`, а также `Match.DefaultMap`, `DefaultStartSet`, `AiConfig`, `Maps` и `StartingSets` разрешаются от корня контента — каталога с `mods.yaml`, а не от директории манифеста. Поэтому `content/isometric/game.yaml` пишет `common/units`, а не `../common/units`. `ContentFiles` по-прежнему запрещает абсолютные пути и выход выше корня.

`GameManifest.Load(path)` находит ближайший родительский `mods.yaml` и использует его каталог как корень. Это сохраняет существующие вызовы редактора и инструментов. Если `mods.yaml` рядом нет, манифест остаётся самостоятельным и его пути считаются от собственной директории.

## Хосты и `--mod`

`--mod` принимает ID из `mods.yaml` (`isometric`, `topdown`) либо явный путь к YAML-манифесту. Без `--mod` Sandbox, headless и replay используют `Default`, то есть изометрию. Top-down остаётся доступным вторым режимом. Лаборатории лежат в `content/labs` и запускаются явным путём; в будущем меню модов они не обязаны отображаться.

Проверка карт `--check-scene-maps` использует top-down манифест, потому что scene-map bundles опубликованы для него. Обычные game-сценарии по умолчанию изометрические.

## Что где лежит

- `common`: terrain/locomotors, общие юниты и здания, оружие, base-модели (на них наследуются изометрические), эффекты, `Simulation`, `SensorRanges`, карты, `supply` start set, AI.
- `isometric`: `game.yaml`, стрелковые/здания overrides, `units.yaml`, оружие, модели, эффекты ракет, `Match`, `Presentation`, иконки и `isometric/start-sets/infantry.yaml`.
- `topdown`: `game.yaml`, стрелковые/здания правила, `Match`, sprite-эффекты ракет и `topdown/start-sets/infantry.yaml`.
- `labs`: diagnostic, indirect-fire и rocky-pass манифесты, ramp-юниты и локомоторы.

## Совместимость

Разделение файлов не изменило gameplay-каталоги: top-down fingerprint остался `6C7772…`, изометрический — `82A683…`; журнал карты «Долина» на тике 3 даёт прежние хеши `3F1947…` и `169BF7…`. `catalog`/`gameplay` отпечатки не зависят от расположения файлов.

Scene-map bundles пересобраны под новый путь top-down манифеста: `mod` теперь `res://content/topdown/game.yaml`, данные переизданы. Проверка зависимостей сцены остаётся обязательной. Обе compiled-карты «Базальтовых террас» переизданы под top-down и изометрический каталоги; `--check-scene-maps` проходит полностью.

## Проверки

- Configuration checks: объявления режимов, default, отсутствие перекрёстных зависимостей, диагностические ошибки `mods.yaml`.
- Headless: `--mod=isometric`, `--mod=topdown`, отсутствие `--mod`, совпадение fingerprint и state hash с прежними значениями.
- Sandbox: `--verify` без `--mod` загружает изометрию; `--mod=topdown` — прежний каталог; `--check-scene-maps` проходит после пересборки bundles.
- `tools/dev.sh test`: 394 OpenWarfare RTS check, 88 Network checks и 20 DeclarativeContent checks; восемь AI2/AI0 проверок падали до задачи и остаются историческим долгом.

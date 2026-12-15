# Набор графики полигона

Оригинальная графика в перечне распространяется по CC BY 4.0. Автор — Dmitry Zorev, OpenWarfareRTS. В подготовке использовались OpenAI Codex, Blender и, для части изображений, OpenAI ImageGen. [Условия и пример атрибуции](../../ASSET-LICENSE.md) · [Перечень файлов](cc-by-4.0-files.txt).

## Курсоры Lockframe

Модели и ключи анимации находятся в `GameAssets/general-models/ui/rts-cursors/lockframe.blend`. Рецепт `build_lockframe.py` запекает ортографические кадры из сохранённой сцены. Оба полигона используют одинаковый PNG с 31 рядом по порядку `RtsCursor` и 12 столбцами кадров. Ячейка 96×96 текселей рисуется в 48×48 логических пикселях с точкой клика в центре. В анимированных состояниях движутся отдельные детали модели, а точка клика сохраняет положение. [Атлас sandbox](../../sandbox/resources/ui/cursors/lockframe.png) · [Атлас sandbox3d](../../sandbox3d/resources/ui/cursors/lockframe.png) · [Спецификация курсоров](../research/rts-orders-and-controls/cursors.md)

## 3D-полигон

Сухой грунт, слоистая грань скалы, выветренная вершина и осыпь перевала `RidgePass` процедурно запечены в бесшовные PNG 256×256. RGB хранит цвет, альфа-канал — микровысоту для смешивания и освещения. Текстуры воспроизводятся командой `python3 tools/generate_ridge_materials.py`. [Рецепт](../../tools/generate_ridge_materials.py) · [Набор материалов](../../sandbox3d/content/terrain/materials/arid-ridge.tres)

У [умеренного предгорья](../../sandbox3d/content/terrain/materials/temperate-foothills.tres) тот же генератор. Он создаёт траву `meadow` размером 512×512 и четыре материала 256×256 для земли, сланца, выветренной плиты и осыпи. В отдельной текстуре `pasture` размером 256×256 каналы RGB управляют плотностью покрова, оттенком и неровностью границ пятен. Шейдер читает эту текстуру как линейные данные.

В [AssetShowcase.tscn](../../sandbox3d/AssetShowcase.tscn) собраны здания, техника и пехота. Для просмотра можно открыть сцену через `./tools/dev.sh editor3d res://AssetShowcase.tscn` и запустить её клавишей F6. Размеры и повороты экземпляров в витрине заданы для сравнения силуэтов.

[Тяжёлая силовая броня](../../sandbox3d/assets/infantry/power-armor.glb) сделана в Blender 5.3 по концепту ImageGen `GameAssets/humanoids/characters/exosuits-v001/02-heavy.png`. Сцена Blender, скрипты, замеры и SHA-256 находятся в `GameAssets/humanoids/characters/power-armor-v001`. У модели 8 892 треугольника, 16 костей и шесть материалов. Панели `TEAM_PRIMARY` получают цвет игрока. Стойка `MixIdle` и бег `MixRunLowReady` используют имена клипов пехоты для совместимости. Все движения созданы процедурно, включая шаг `HeavyWalk` для витрины.

[Пулемётчик 3D](../../sandbox3d/assets/infantry/heavy-gunner.glb) и [спрайты изометрического режима](../../sandbox/resources/units/isometric/heavy-gunner.tres) подготовлены из `GameAssets/humanoids/characters/power-armor-v007/heavy`. Процедурная модель Blender 5.3 использует концепты ImageGen и скелет из v001. Облегчённая модель содержит 12 850 треугольников, 63 кости и карту нормалей 1024 × 1024. Godot извлекает её в `heavy-gunner_normal.png`.

Для обычного sandbox из детальной сетки с 69 024 треугольниками собран [атлас](../../sandbox/assets/units/isometric/heavy-gunner.png) 8160 × 8160. Ячейка 408 × 408, опора (204, 300), камера 35,2644°, восемь направлений от севера по часовой стрелке. В каждой группе из 50 кадров индекс 0 занимает стойка, 1–9 бег, 10–13 раскрутка, 14–39 очередь с возвратом в стойку, 40–49 отдых. Пурпурные участки перекрашивает `team_sprite.gdshader`. Команды выполняются из `GameAssets/humanoids` с Pillow для упаковки.

```sh
p=characters/power-armor-v007
tools/blender.sh "$p/heavy/power-armor-v7.blend" -P "$p/iso.py"
python3 "$p/pack_iso.py" ../../OpenWarfare/sandbox
cp "$p/heavy/power-armor-baked.glb" ../../OpenWarfare/sandbox3d/assets/infantry/heavy-gunner.glb
```

[Раскрутка](../../src/OpenWarfareRTS.Godot/Audio/gunner-spin.wav), [пять вариантов выстрела](../../src/OpenWarfareRTS.Godot/Audio/gunner-shot-1.wav) и [затухание](../../src/OpenWarfareRTS.Godot/Audio/gunner-tail.wav) взяты из третьего фрагмента присланного `vulcan-machine-gun-series.mp3` (SHA-256 `c4aac5ac92d3dab1bb1aca262960e8c9c9867b1b1a897f6180036a788a9e06cc`). Раскрутка длится 400 мс, каждый выстрел 90 мс, затухание 340 мс. Обе сборки используют общие монофайлы PCM 16 бит, 32 кГц. Лицензия исходной записи не указана. Эти семь файлов не входят в перечень CC BY 4.0.

[Огнемётчик «Графит»](../../sandbox3d/assets/infantry/flamethrower.glb) сделан в Blender 5.3 на основе силовой брони v007. Источники и контрольные суммы хранятся в `GameAssets/humanoids/characters/flamethrower-v001`, для окраски см. `palettes/checks.json`. В GLB 10 130 треугольников, 67 костей, пять клипов, карта базового цвета 2048 × 2048 и карта нормалей 1024 × 1024. [Атлас](../../sandbox/assets/units/isometric/flamethrower.png) и [портрет](../../sandbox/assets/icons/exosuits/flamethrower.png) собраны из той же модели. У [SpriteFrames](../../sandbox/resources/units/isometric/flamethrower.tres) те же 400 кадров и опора, что у пулемётчика. Оба режима рисуют пламя и воспроизводят синтезированный шум по событиям игры.

```sh
p=characters/flamethrower-v001
tools/blender.sh -P "$p/iso.py"
python3 "$p/pack_iso.py" ../../OpenWarfare/sandbox
cp "$p/palettes/02-graphite.glb" ../../OpenWarfare/sandbox3d/assets/infantry/flamethrower.glb
```

[Такелажник](../../sandbox3d/assets/infantry/rigger.glb) сделан в Blender 5.3 на основе силовой брони. Сцена, скрипты, измерения и SHA-256 находятся в `GameAssets/humanoids/characters/rigger-v002`. Игровая модель содержит 12 136 треугольников и 75 костей. Ключи движений созданы процедурно. Для размаха рук использованы только замеры из предоставленного `Walking.fbx`. Сам FBX и его ключи не входят в игру.

[Изометрический атлас](../../sandbox/assets/units/isometric/rigger.png) и [портрет](../../sandbox/assets/icons/exosuits/rigger.png) получены из детальной модели. В [SpriteFrames](../../sandbox/resources/units/isometric/rigger.tres) 584 кадра для восьми направлений. Ячейка 280 × 280 с опорой (140, 212). В обоих режимах Такелажник строит и помогает с улучшениями манипулятором, захватывает объекты сканером и ремонтирует сварочной горелкой. Источники лучей на манипуляторе, горелке и сканере в 3D следуют за костями, в изометрии позиции взяты из тех же поз при рендере.

Центр снабжения, бараки и завод изготовлены в Blender по приложенным концептам. Редактируемые сцены, предпросмотр и скрипты сборки находятся в соседнем репозитории в `Assets/buildings/supply-center` и `Assets/buildings/production-buildings`. [Центр снабжения](../../sandbox3d/assets/supply-center/supply-center.glb) · [Бараки](../../sandbox3d/assets/production-buildings/barracks.glb) · [Завод](../../sandbox3d/assets/production-buildings/factory.glb)

| Роль | Ресурс в `sandbox3d/assets` | Происхождение |
| --- | --- | --- |
| Электростанция, радар, кран, вертолётная площадка | `infrastructure/*.glb` | Модели OpenWarfare RTS по концептам из соседнего репозитория `Assets/buildings/base-infrastructure-concepts`. Исходники Blender и рецепты в `Assets/buildings/infrastructure`. |
| Шахта | `infrastructure/mine.glb`, `infrastructure/mine-upgraded.glb` | Общая площадка 3×4, открытый копёр у нейтральной шахты и высокая надстройка с погрузчиком после улучшения. Исходник Blender и рецепт в `GameAssets/buildings/infrastructure/mine`. |
| Нефтяная вышка | `infrastructure/oil-derrick.glb` | Решётчатая мачта с площадками обслуживания, нефтехранилище и насосный блок на основании 3×3. Исходник Blender и рецепт в `GameAssets/buildings/infrastructure/oil-derrick`. |
| Морская верфь | [`infrastructure/naval-shipyard.glb`](../../sandbox3d/assets/infrastructure/naval-shipyard.glb) | Два понтона с открытым судовым проходом, мастерской и поворотным краном. Подвижные детали имеют собственные узлы. Исходник Blender, предпросмотр и рецепт в `GameAssets/general-models/buildings/infrastructure/naval-shipyard`. |
| Аэродром | `infrastructure/airfield.glb` | Модель OpenWarfare RTS с компоновкой по референсу USA Airfield из C&C Generals. Исходник Blender в `Assets/buildings/infrastructure/airfield`. |
| Истребитель | `vehicles/fighter.glb` | Оригинальный самолёт со стреловидным крылом, двумя килями и отдельным мешем шасси. Исходник Blender и рецепт в `GameAssets/vehicles/fighter`. |
| Авиационная ракета | `sandbox/assets/effects/air-missile.glb`, `sandbox3d/assets/vehicles/air-missile.glb` | Оригинальная низкополигональная модель из колец и плоских стабилизаторов. Ось носа −Z, длина 2. На подвеске и в полёте масштаб задаёт `Effect.Size`. |
| AWACS и штурмовик | `vehicles/awacs.glb`, `vehicles/attack-aircraft.glb` | Двухбалочный разведчик с круглым диском радара и штурмовик с двумя гондолами. По 32 изометрических ракурса на земле и в воздухе, вид сверху и иконки. Исходники Blender в `GameAssets/vehicles/fixed-wing`. [AWACS](sources/awacs-twin-boom-concept.png) · [Штурмовик](sources/attack-armored-concept.png) |
| Бомбардировщик | `vehicles/bomber.glb` | Летающее крыло с четырьмя утопленными соплами и отдельным шасси. По 32 изометрических ракурса на земле и в воздухе, вид сверху и иконка. Исходник Blender в `GameAssets/vehicles/bomber`. [Концепт](sources/bomber-flying-wing-concept.png) |
| Перехватчик | `vehicles/interceptor.glb` | Дельта-крыло, переднее горизонтальное оперение и один киль. По 32 изометрических ракурса с выпущенным и убранным шасси, вид сверху и иконка. Исходник Blender в `GameAssets/vehicles/interceptor`. [Концепт](sources/attack-delta-concept.png) |
| Транспортный самолёт | `vehicles/transport-aircraft.glb` | Длинный грузовой фюзеляж, четыре двигателя и двухкилевое оперение. По 32 изометрических ракурса с выпущенным и убранным шасси, вид сверху и иконка. Исходник Blender в `GameAssets/vehicles/transport-aircraft`. [Концепт](sources/bomber-conventional-concept.png) |
| Парашют транспортного самолёта | `sandbox/assets/effects/transport-aircraft-parachute.png` | Изометрический спрайт встроенного ImageGen. [Запрос и обработка](#спрайт-парашюта-транспортного-самолёта) |
| Боевые дроны | `vehicles/QuadDrone.tscn`, `vehicles/RingDrone.tscn` | Квадрокоптер с Х-образной рамой и дрон с одним кольцевым ротором. Для каждого корпуса и нижней турели по 32 отдельных изометрических ракурса. Исходники Blender в `GameAssets/vehicles/combat-drones`. [Квадрокоптер](sources/combat-drone-quad-concept.png) · [Кольцевой](sources/combat-drone-ring-concept.png) |
| Квадрокоптер с гранатой | `vehicles/QuadDroneGrenade.tscn` | Штатный корпус квадрокоптера, неподвижный нижний модуль и отдельная модель гранаты. У каждого из двух новых компонентов по 32 ракурса. Исходник Blender в `GameAssets/vehicles/combat-drones`. |
| Дрон «Летающее крыло» | `vehicles/flying-wing-drone.glb` | Компактное бесхвостое крыло с носовой оптикой и парой утопленных сопел. По 32 изометрических ракурса. Исходник Blender в `GameAssets/vehicles/combat-drones`. [Концепт](sources/combat-drone-flying-wing-concept.png) |
| Двухроторный дрон | `vehicles/twin-duct-drone.glb` | Узкий корпус с двумя кольцевыми роторами, парными боковыми модулями и наклонными килями. 32 изометрических ракурса. Исходник Blender в `GameAssets/vehicles/combat-drones`. [Концепт](sources/combat-drone-twin-duct-concept.png) |
| Конвертоплан поддержки | `vehicles/tiltrotor.glb` | Кольцевые винты, носовой автомат и сквозной десантный отсек на четыре места. Исходник Blender в `GameAssets/vehicles/tiltrotor-family`. |
| Ракетный конвертоплан | `vehicles/missile-tiltrotor.glb` | Узкая кабина, закрытые борта и два ракетных блока на коротких крыльях. Исходник Blender в `GameAssets/vehicles/tiltrotor-family`. |
| Тяжёлый воздушный транспорт | `vehicles/heavy-air-transport.glb` | Четыре поворотные мотогондолы с кольцевыми винтами, отдельная кормовая аппарель и трюм под технику. Исходник Blender в `GameAssets/vehicles/heavy-air-transport`. |
| Supply Carryall | `vehicles/supply-carryall.glb`, `vehicles/supply-carryall-container.glb` | Узкая центральная балка, вынесенные роторы и магнитный захват. Игровой `supply-tiltrotor` показывает внешний контейнер при состоянии `loaded`. В 3D-витрине есть сборка со штатным средним танком под захватом. Исходник Blender в `GameAssets/vehicles/supply-carryall`. |
| Carryall | `vehicles/supply-carryall.glb` | Отдельный транспорт для одной наземной машины. Спрайты корпуса общие со снабженцем. Составная модель машины рисуется под корпусом и поворачивается вместе с ним. |
| Строительный конвертоплан | `vehicles/construction-tiltrotor.glb` | Ступенчатый корпус с сервисными панелями, четыре мотогондолы с отдельными винтами. Исходник Blender в `GameAssets/vehicles/construction-tiltrotor`. |
| Бункер | `infrastructure/bunker.glb` | Шестиугольный корпус OpenWarfare RTS с одним узлом `TurretMount`. Исходник Blender в `Assets/buildings/infrastructure/bunker`. |
| Стелс-генератор и генератор щита | `infrastructure/stealth-generator.glb`, `infrastructure/shield-generator.glb` | Модели OpenWarfare RTS по концептам инфраструктуры. Исходники Blender в `Assets/buildings/infrastructure`. |
| Телепорт | `infrastructure/teleport-gate.glb` | Сквозная арка с двухклеточным проездом на фундаменте 4×4. Площадка и арка отрисовываются отдельными слоями. Исходник Blender в `GameAssets/buildings/infrastructure/teleport-gate`. [Концепт](sources/teleport-gate-concept.png) |
| Туннели | `infrastructure/tunnel-{cliff,shallow,flat}[-destroyed].glb` | Модуль с бетонной рамой, заведённой в отвесную стену, низкий портал со скошенной задней стенкой для ровного грунта и утопленный въезд. Оба состояния каждого входа показаны на [полигоне туннелей](../../sandbox3d/TunnelShowcase.tscn). Исходники Blender в `GameAssets/buildings/infrastructure/tunnels`. |
| Нефтепереработка | `kenney/refinery.glb` | `building-c` из [Kenney City Kit (Industrial) 2.0](https://kenney.nl/assets/city-kit-industrial). GLB использует общий `Textures/colormap.png`. |
| Средний танк | `vehicles/MediumTank.tscn` | Корпус и башня OpenWarfare RTS в отдельных GLB. Исходник Blender и рецепт в соседнем репозитории `Assets/vehicles/medium-tank`. |
| Эскортный корвет и гранёный эсминец | `naval/escort-corvette.glb`, `naval/faceted-destroyer.glb`, `naval/escort-corvette-turret.glb`, `naval/faceted-destroyer-turret.glb` | Неизменённые корпуса из `GameAssets/general-models/vehicles/corvettes/escort-monohull` и `GameAssets/general-models/vehicles/faceted-destroyer/faceted-flush-deck-destroyer`. Отдельные башни взяты из `GameAssets/general-models/vehicles/escort-frigate/aa-turret` и `GameAssets/general-models/vehicles/faceted-destroyer/destroyer-bow-turret`. Те же исходники использованы для изометрических ракурсов. [Происхождение](naval-art.json) |
| Зенитно-противопехотный танк | `vehicles/MixedTank.tscn` | Шасси среднего танка и новая башня с четырьмя стволами, отдельным ракетным блоком и радаром. Исходник Blender, рецепт и предпросмотр в `GameAssets/vehicles/mixed-tank`. |
| Гусеничный БТР | `vehicles/TrackedAPC.tscn` | Корпус и башня OpenWarfare RTS в отдельных GLB. Исходник Blender и рецепт в соседнем репозитории `Assets/vehicles/tracked-apc`. |
| Багги-разведчик MRAP | `vehicles/RadarBuggy.tscn` | Шасси 4×4 с кормовым радаром и отдельный пулемётный модуль. Исходник Blender и рецепт в `GameAssets/vehicles/radar-buggy`. |
| Грузовик 6×6 | `vehicles/EngineeringTruck.tscn`, `SupplyTruckEmpty.tscn`, `SupplyTruckLoaded.tscn`, `SalvoTruck.tscn`, `CruiseTruck.tscn` | Общее шасси с анимацией колёс и пять сменных модулей. Сборки доступны в `AssetShowcase.tscn`. Исходник Blender и рецепт в соседнем репозитории `Assets/vehicles/military-truck`. |
| Колёсная САУ и мобильное ПВО | `vehicles/WheeledArtillery.tscn`, `vehicles/WheeledAirDefense.tscn` | Оригинальное шасси 6×6, две поворотные башни и отдельная головка радара. Исходник Blender и рецепт в `Assets/vehicles/wheeled-artillery`. |
| Инженерная машина | `quaternius/engineer.glb` | `Tank4.glb` из того же зеркала. В Blender 5.3 удалён меш `Tank_Gun`, применён масштаб оставшегося `Tank_Turret` и переэкспортированы четыре клипа гусениц. [Исходник Blender](sources/sandbox3d-engineer.blend) · [Папка оригинальных .blend](https://drive.google.com/drive/folders/1MsH24X-roZs9c_UILBbchk2Ue5cMeE9A). |
| Пехотинец | `quaternius/Infantry.tscn`, `quaternius/swat-armored.glb` | Бронированный SWAT на базе Quaternius Ultimate Modular Men (CC0). Восемь клипов перенесены из Mixamo, Universal Animation Library (CC0) и исходной модели. В игровом сценарии используются стойка и бег с винтовкой у корпуса. [Происхождение и контрольные суммы](swat-infantry.json) |
| Снайпер | `quaternius/Sniper.tscn`, `quaternius/sniper.glb` | Бронированный снайпер с боковой оптикой, спинной плитой и длинной винтовкой. Восемь клипов на исходном риге доступны в витрине. [Происхождение и контрольные суммы](sniper-infantry.json) |
| Тяжёлый гранатомётчик | `quaternius/Rocketeer.tscn`, `quaternius/rocketeer.glb` | Стойка, бег на месте и выстрел. Труба закреплена на грудной кости и движется вместе с плечом и кистями. [Происхождение и контрольные суммы](rocketeer-infantry.json) |

Модели Kenney и Quaternius распространяются по CC0-1.0. Уведомления авторов лежат рядом с GLB в [каталоге Kenney](../../sandbox3d/assets/kenney/LICENSE.txt) и [каталоге Quaternius](../../sandbox3d/assets/quaternius/LICENSE.txt). Для инженерной машины проверена геометрия с однотонными материалами. В исходном кузове и гусеницах есть раздельные вершины на швах и скрытые пары граней, UV-развёрток нет.

### Изометрические спрайты туннелей

Каждый [ресурс SpriteFrames](../../sandbox/resources/buildings/isometric/tunnels/) содержит `stand-0…3` и `destroyed-0…3` с четырьмя поворотами по 90°. Общая точка привязки лежит на уровне прилегающего грунта. Низкий портал ставится на ровную поверхность. Для утопленного входа в 3D нужен вырез над спуском, чтобы были видны внутренние стенки.

| Концепт | Ресурс | Size | Pivot |
| --- | --- | --- | --- |
| [Вход в скале](sources/tunnel-cliff-concept.png) | `tunnel-cliff.tres` | `[7.02920, 7.05109]` | `[0.64486, 0.64286]` |
| [Низкий портал](sources/tunnel-shallow-concept.png) | `tunnel-shallow.tres` | `[5.93431, 5.97810]` | `[0.60517, 0.60440]` |
| [Утопленный вход](sources/tunnel-flat-concept.png) | `tunnel-flat.tres` | `[5.36496, 5.38686]` | `[0.51429, 0.51626]` |

### SHA-256 исходников

| Файл | SHA-256 |
| --- | --- |
| `kenney_city-kit-industrial_2.0.zip` | `5b381164e5760f3830a2dbee43b972deee38b2a695d091b56e238ab2910c96d2` |
| `Universal_Animation_LibraryStandard.zip` | `18ff1a7215f4852b320203e8aaf02a1578b5c8eef9027fbaedfcedc7b85a3ac2` |
| `Tank2.glb` | `d46acaeb563f401bfb389bd7708342f97d0cd62f9b2c6dc88f8537be8c85ed80` |
| `Tank3.glb` | `1763818d11cb5cef32dcbe9cf52af108710310c034591e9bdf4555847e73e979` |
| `Tank4.glb` | `dd99da632fd89cae38aa6bc4af4179364bb592f87fac3e2abac4c60af55f2f1a` |
| `pistol.glb` | `4622ab2909aa0f4e88b74a13f52f9e28183a6ff5fca5896fc7e98d44008f2148` |

В [сцене гражданского квартала](../../sandbox3d/CivilianShowcase.tscn) показаны семь зданий в обычном, гарнизонном и повреждённом состояниях. Откройте сцену в Godot и запустите её клавишей F6. Исходники Blender и рецепт находятся в `GameAssets/buildings/civilian`.

## 2D-полигон

У морской верфи восемь подготовленных кадров с общей опорой. Четыре изометрических ракурса показаны в покое и в работе. Для ватерлинии на высоте 0,26 м над днищем используется линейная карта высот в диапазоне 0–2 м. [Цветной атлас](../../sandbox/assets/buildings/isometric/naval-shipyard-isometric.png) · [Карта высот](../../sandbox/assets/buildings/isometric/naval-shipyard-height.png)

У тяжёлого транспорта 32 изометрических ракурса для каждого положения аппарели и две фазы винтов в полёте. Аппарель опущена на земле и закрыта в воздухе. Вид сверху использует ту же модель и оба состояния. [Наземный атлас тяжёлого транспорта](../../sandbox/assets/units/isometric/heavy-air-transport.png) · [Полётный атлас тяжёлого транспорта](../../sandbox/assets/units/isometric/heavy-air-transport-airborne.png)

У обоих конвертопланов по 32 ракурса на земле и в полёте. Кольца наклоняются вперёд, винты используют две фазы вращения. У транспорта `tiltrotor` на земле открыт десантный отсек, а эффект выстрела выходит из автомата под носом. У `missile-tiltrotor` эффект запуска привязан к правому блоку. [Транспорт поддержки](../../sandbox/assets/units/isometric/tiltrotor.png) · [Ракетная версия](../../sandbox/assets/units/isometric/missile-tiltrotor.png)

У `fighter` по 32 изометрических ракурса с выпущенным и убранным шасси. Состояние `airborne` переключает атласы с общей опорной точкой. Запуск ракеты начинается из точки под фюзеляжем и учитывает курс и высоту. [Наземные ракурсы](../../sandbox/assets/units/isometric/fighter.png) · [Полётные ракурсы](../../sandbox/assets/units/isometric/fighter-airborne.png)

У автоматчика в изометрии десять атласов по восемь направлений. Кадры сняты с общей опорной точкой, а панели перекрашиваются шейдером по владельцу. Трассер начинается у ствола первого кадра выстрела и следует направлению оружия. В атласе `throw-windup` граната в кисти. С первого кадра `throw-release` граната летит по дуге из точки выпуска соответствующего ракурса. Источник Blender находится в соседнем репозитории `GameAssets/characters/quaternius-infantry-v001`. [SpriteFrames](../../sandbox/resources/units/isometric/swat-rifleman.tres) · [Манифест с параметрами экспорта](swat-infantry.json)

Воспроизведение из корня OpenWarfare RTS с Blender и Python с Pillow:

```sh
work=$(mktemp -d)
../GameAssets/tools/blender.sh -P "$PWD/tools/render_swat_art.py" -- \
  "$PWD/../GameAssets/characters/quaternius-infantry-v001/swat-armored.blend" "$work" \
  "$PWD/../GameAssets/characters/quaternius-infantry-v001/Swat-comparison.blend"
python3 tools/pack_swat_art.py "$work"
```

У снайпера восемь направлений для каждой из восьми анимаций. В матче используются стойка, бег с винтовкой у корпуса, прицеливание во время подготовки и выстрел. Трассер выходит из дула. Наплечники, броневоротник и спинная плита принимают цвет владельца. [SpriteFrames](../../sandbox/resources/units/isometric/sniper.tres) · [Манифест](sniper-infantry.json)

Для сборки снайпера используется тот же пайплайн с флагом `--sniper`.

```sh
work=$(mktemp -d)
../GameAssets/tools/blender.sh -P "$PWD/tools/render_swat_art.py" -- \
  "$PWD/../GameAssets/characters/sniper-armored-v001/sniper-armored.blend" "$work" --sniper
python3 tools/pack_swat_art.py "$work" --sniper
```

У гранатомётчика четыре последовательности по восемь направлений. Подготовка и выстрел используют один Blender Action, разделённый маркером `Launch`. Точка запуска измерена на первом кадре выстрела. Наплечники и спинная плита принимают цвет владельца. [SpriteFrames](../../sandbox/resources/units/isometric/rocketeer.tres) · [Манифест](rocketeer-infantry.json)

```sh
work=$(mktemp -d)
../GameAssets/tools/blender.sh -P "$PWD/tools/render_swat_art.py" -- \
  "$PWD/../GameAssets/characters/rocketeer-animated-v001/rocketeer-animated.blend" "$work" --rocketeer
python3 tools/pack_swat_art.py "$work" --rocketeer
```

У `radar-buggy` по 32 изометрических ракурса корпуса и пулемётной турели. Колёса имеют две фазы движения. Турель использует направление оружейного канала `main`, а эффект выстрела привязан к дульной точке. [Атлас корпуса](../../sandbox/assets/units/isometric/radar-buggy-hull.png) · [Атлас турели](../../sandbox/assets/units/isometric/radar-buggy-turret.png)

У среднего танка в изометрии по 32 ракурса корпуса и башни, две фазы гусениц в движении и командные панели. Поле `MuzzleLocal` задаёт точку вспышки в единицах сцены относительно опорной точки. Она поворачивается вместе с направлением текущего кадра башни. [Корпус](../../sandbox/assets/units/isometric/medium-tank-hull.png) · [Башня](../../sandbox/assets/units/isometric/medium-tank-turret.png)

В объявлении детали `Parts` поле `Offset: [x, y]` задаёт смещение в плоскости карты с учётом поворота родителя. `HeightOffset` задаёт высоту относительно `Parent` в тех же единицах. Положительное значение поднимает деталь, отрицательное опускает. Высоты суммируются вдоль цепочки родителей. В ортографической изометрии смещение проецируется на экран, а порядок перекрытия по-прежнему задают `Layer` и `FarLayer`. Для повторного использования башни указывайте один `Resource` и подходящий `HeightOffset` в модели каждой машины или постройки.

Для внешнего транспорта `Model.CargoOffset: [x, height, z]` задаёт положение опорной точки груза относительно корпуса. Горизонтальное смещение вращается с транспортом. Корпус и башня закреплённой машины используют курс транспорта и рисуются в его слое под планером.

У Carryall `PickScale` уменьшает радиус клика отдельно от размера спрайта. `CargoParachute` задаёт текстуру купола для режима выгрузки `parachute`.

У `tank-mixed` корпус среднего танка и три отдельных атласа по 32 ракурса. Пушечный блок и ракетная надстройка ориентируются по своим оружейным каналам. Каждому каналу соответствует собственная точка выстрела. Радар вращается вокруг крепления на пушечной башне. Модели содержат 4 040, 1 824 и 540 треугольников соответственно. Проверка геометрии пройдена с допустимыми плоскими многоугольниками и скрытыми стыками деталей. [Изометрические модели](../../sandbox/content/isometric/models/tanks.yaml)

Гусеничный БТР использует корпус с двумя фазами гусениц, общую точку крепления и три взаимозаменяемые башни. Корпус и каждый модуль имеют по 32 направления. Переднее крепление поворачивается вместе с корпусом, башня следует направлению наведения. [Атлас корпуса](../../sandbox/assets/units/isometric/tracked-apc-hull.png) · [Пулемётная башня](../../sandbox/assets/units/isometric/tracked-apc-turret.png) · [Ракетная башня](../../sandbox/assets/units/isometric/tracked-apc-missiles.png) · [Пушечная башня](../../sandbox/assets/units/isometric/tracked-apc-cannon.png)

Модульный грузовик использует общее шасси для строителя, снабжения, MLRS и Tomahawk. У всех деталей 32 направления, у шасси две фазы движения колёс. Кабина и палуба имеют отдельные спрайты для перекрытия задних модулей. Кузов переключается по состоянию `loaded`. Поворот крана следует за стройплощадкой или ремонтом, установки вращаются по направлению оружейного крепления. `FarLayer` задаёт слой детали, когда её точка крепления находится за корпусом относительно камеры. Для готовой ракеты Tomahawk `MuzzleLocal` задаёт опору хвоста на направляющей. [Модели грузовиков](../../sandbox/content/isometric/models/support-vehicles.yaml) · [Ракетные установки](../../sandbox/content/isometric/models/rocket-carriers.yaml)

Колёсная САУ и мобильное ПВО используют одно шасси, поворотные оружейные модули и отдельный радар ПВО. У корпуса, кабины, обеих башен и радара по 32 направления. Точка радара следует за поворотом ракетной установки, сам радар вращается вокруг неё независимо. В изометрическом моде обе машины доступны в очереди завода. [Изометрические модели](../../sandbox/content/isometric/models/wheeled-artillery.yaml)

Для `sandbox3d` в GLB башни САУ Дмитрия Зорева выделены шарнир ствола и подвижная точка вылета снаряда. Редактируемый исходник и рецепт находятся в `GameAssets/general-models/vehicles/wheeled-artillery`. [Лицензия модели](../../ASSET-LICENSE.md)

У среднего танка Дмитрия Зорева в `sandbox3d` тоже выделены ствол с осью подъёма и подвижный дульный срез. Исходник находится в `GameAssets/general-models/vehicles/medium-tank`. [Лицензия модели](../../ASSET-LICENSE.md)

У гусеничного БТР, разведывательного багги и комбинированного танка того же автора выделены подвижные блоки стволов. Их редактируемые исходники находятся в каталогах `tracked-apc`, `radar-buggy` и `mixed-tank` в `GameAssets/general-models/vehicles`. У комбинированного танка четыре дульные метки соответствуют порядку стрельбы из YAML. [Лицензия моделей](../../ASSET-LICENSE.md)

У шахты две изометрические модели по четыре четверть-оборота. Состояние `owned` заменяет открытый копёр улучшенной шахтой с высокой надстройкой, конвейером и цветом владельца. Обе версии используют одну опорную точку в центре площадки 3×4. [Обычная шахта](../../sandbox/assets/buildings/isometric/mine.png) · [Улучшенная шахта](../../sandbox/assets/buildings/isometric/mine-upgraded.png)

Нефтяная вышка использует четыре ракурса с опорой на центр площадки 3×3. Панели на оголовке, резервуаре и насосном блоке принимают цвет владельца. [Атлас вышки](../../sandbox/assets/buildings/isometric/oil-derrick.png)

Гражданские здания в изометрии имеют четыре ракурса и пять состояний корпуса. Гарнизон отображается мешками и полосами цвета владельца. При повреждении пропадает часть верхнего угла здания, при критическом повреждении обрушение захватывает ещё один этаж. Все состояния сохраняют общую опорную точку и размеры участка. [Жилые здания](../../sandbox/content/isometric/models/civilian-housing.yaml) · [Общественные здания](../../sandbox/content/isometric/models/civilian-services.yaml)

Изометрические электростанция, радар, кран, вертолётная площадка и аэродром имеют по четыре ракурса корпуса. Кран и радар используют общее основание. Антенна и стрела крана используют отдельные атласы по 16 направлений. Радар вращается во времени симуляции. Для крана адаптер берёт направление из цели приказа строительства или из ремонтного крепления и переключает кадры подъёма крюка. [Здания базы](../../sandbox/content/isometric/models/base-buildings.yaml) · [Аэродромы](../../sandbox/content/isometric/models/airfields.yaml)

Изометрический бункер имеет четыре ракурса корпуса. Пушечное и комбинированное улучшения устанавливают один поворотный модуль в центре крыши. У каждого модуля 16 направлений. [Атлас корпуса](../../sandbox/assets/buildings/isometric/bunker.png)

У обоих генераторов четыре ракурса. Излучатель стелс-генератора использует отдельный атлас на 16 направлений и ускоряется по мере развёртывания. Генератор щита размещается как пассивное здание 4 × 4. [Атлас стелс-генератора](../../sandbox/assets/buildings/isometric/stealth-generator.png) · [Атлас генератора щита](../../sandbox/assets/buildings/isometric/shield-generator.png)

В изометрическом моде центр снабжения, бараки и завод используют по четыре поворота и кадры ворот, отрендеренные из моделей Blender. Завод имеет отдельный набор кадров после тяжёлого улучшения. Розовые панели перекрашиваются шейдером по владельцу. Графика подключается из каталога моделей при запуске `./tools/dev.sh run --mod=isometric`. [Атлас центра снабжения](../../sandbox/assets/buildings/supply-center.png) · [Атлас бараков](../../sandbox/assets/buildings/isometric/barracks.png) · [Атлас завода](../../sandbox/assets/buildings/isometric/factory.png) · [Производственные здания](../../sandbox/content/isometric/models/production-buildings.yaml) · [Объекты снабжения](../../sandbox/content/isometric/models/resource-sites.yaml)

Корпуса, башни и боеприпасы полигона непрямого огня подготовлены из оригинальных атласов ImageGen. [Промпты и SHA-256](indirect-fire-art.json).

16 ноября 2026 добавлены инженерный конвертоплан, конвертоплан снабжения и тяжёлый четырёхроторный транспорт. [Промпты, источники и SHA-256](air-support-art.json) · [Техническая нормализация через Godot](../../tools/prepare_air_support_art.gd). Встроенный imagegen создаёт RGBA-источники, нормализация сохраняет изображение и альфу, укладывает их в 1024×1024 и создаёт SpriteFrames. Роторы используют существующий отдельный анимируемый слой.

Сгенерирован 4 ноября 2026 года встроенным `image_gen`, затем скопирован в проект. Внешние игровые ассеты не заимствовались. [Промпты, происхождение и SHA-256](generated-art.json).

- `sandbox/assets/units`: семь RGBA PNG — два пехотинца, корпус БТР, две его башни, корпус/башня танка. Вид сверху; рисунок поворачивается адаптером. Для ракетной башни используется первый вариант: уточняющая правка перспективы не прошла фильтр сервиса.
- `sandbox/assets/terrain`: семь непрозрачных PNG — road, grass, mud, water, forest, swamp, mountains. Пока один рисунок на тип, без переходных тайлов между типами.
- `sandbox/resources/units`: SpriteFrames ресурсы с последовательностями stand/travel/shoot. У пехоты travel содержит четыре кадра, stand/shoot — нейтральный кадр того же цикла. У техники пока по одному рисунку; выстрел дополняется процедурными эффектами.
- `sandbox/resources/terrain`: Texture2D/AtlasTexture ресурсы. `.png.import` фиксирует mipmaps для масштаба камеры; `.godot` в репозиторий не входит.

Первоначальные исходники 1254×1254. Дополнительные листы ходьбы 2172×724 сохранены в `sources`; игровые атласы `*-walk.png` — 2048×512. [Промпты и SHA-256 ходьбы](infantry-walk.json), [скрипт нормализации](../../tools/prepare_infantry_walk.py), [предпросмотр исходной окраски](infantry-walk-preview.gif). Встроенный image_gen использован для генерации и правок; скрипт выполняет техническую нарезку/выравнивание, без рисования новых поз. Альфа — прозрачность, magenta-панели RGB — командная окраска. Нормированные pivots и размеры в models.yaml учитывают, что центр вращения башни не совпадает с центром canvas. Ресурсы можно заменить самостоятельно; Unit и симуляция от файлов картинок не зависят.

Стандартный `tools/dev.sh run` импортирует ресурсы перед запуском, поэтому свежему checkout не нужен заранее подготовленный импорт-кэш. Headless сценарий `--showcase` читает units.yaml и terrain.yaml, без графических ресурсов.

### Изометрические модели амфибий

Моделируйте корпус целиком, включая днище, ходовую и борта ниже предполагаемой ватерлинии. Опорная точка корпуса лежит на уровне контакта с землёй. Запекайте видимую высоту каждого пикселя из той же ортографической камеры, в тех же 32 ракурсах и во всех фазах, что и цветной кадр. Корпус, кабину и независимо вращающиеся детали запекайте отдельно. Высоты всех деталей отсчитываются от опорной точки машины. При переносе сокета в начало координат для запекания модуля сохраняйте его высоту.

Файл `*-height.png` повторяет размер, обрезку и раскладку цветного атласа. Каждый пиксель хранит линейную высоту ближайшей видимой поверхности. Значение 0 соответствует отсутствию поверхности, значения 1–255 покрывают диапазон высот 0–2 в единицах модели. Альфа берётся из цветного кадра. Для полупрозрачных краёв высота продолжается из ближайших пикселей геометрии. Импортируйте карту высот как числовую текстуру с хранением без потерь, без sRGB-преобразования и mipmaps. Шейдер читает её ближайшим отсчётом.

В описании модели укажите `Model.Parts.<часть>.HeightAtlas` для запечённых частей и `Model.WaterDraft` для осадки всей машины в тех же единицах до применения `Model.Scale`. Сейчас осадка БТР составляет 0.43, инженерной машины — 0.50. Адаптер плавно смешивает сухую и плавающую позы по доле воды под носом, серединой и кормой. На мостах используется сухая поза. Ватерлиния и атласы относятся к отображению. Подготовка новых атласов описана в репозитории GameAssets, в `general-models/vehicles/amphibious-height-atlases.md`. [БТР](../../sandbox/content/isometric/models/apcs.yaml) · [Инженерная машина](../../sandbox/content/isometric/models/support-vehicles.yaml)

### Изометрический флот

Цветовые атласы и карты высот флота запекаются из моделей `GameAssets/general-models`. У кораблей 32 ракурса, у верфи — четыре. Корпусы, башни, радары и кормовые модули фрегатов и «Бастиона» собираются из отдельных слоёв на сокетах. `tools/prepare_naval_art.py` устанавливает атласы без перекодирования, сохраняет их диапазоны высот и записывает SHA-256. Диапазон каждого слоя передаётся в игровой шейдер. Исходник мины и буя, отдельные GLB и атласы лежат в `GameAssets/general-models/vehicles/naval-deployables`. [Паспорт флота](naval-art.json) · [Модульные модели](../../sandbox/content/isometric/models/naval-modular.yaml)

Двухпоплавковый буй собран по выбранному концепту с укороченными поплавками. У двухбалочного противолодочного конвертоплана отдельные мотогондолы, винты и стойки шасси. В игре используются атласы посадки и висения. Исходник в `GameAssets/general-models/vehicles/asw-tiltrotor` также содержит позу горизонтального полёта с цветовым атласом и картой высот. [Листы и промпты ImageGen](naval-specialist-concepts.json)

Инженерный катамаран использует совмещённую модель с припаркованным дроном и отдельные слои корпуса и крана в рабочих состояниях. Изометрический атлас летающего дрона содержит четыре фазы вращения винтов на направление. Иконки флота и верфи собраны из тех же изометрических моделей штатным генератором `tools/build_unit_icons.py`. [Каталог иконок](../../sandbox/content/isometric/icons/naval.yaml)

`python3 tools/prepare_naval_art.py ../GameAssets/general-models` копирует атласы и пересобирает SpriteFrames. Для проверки на воде запустите `./tools/dev.sh run --naval`.

### Деревья для изометрической карты

Дуб, двуствольная берёза и сосна в [каталоге деревьев](../../sandbox/assets/terrain/trees/) собраны процедурно в Blender. Геометрия и цвета граней оригинальные. Лицензия CC BY 4.0 указана в [инвентаре](cc-by-4.0-files.txt). Каждый GLB содержит один меш с опорой в центре клетки на уровне земли. Габариты кроны по земле укладываются в клетку при единичном масштабе. Изометрические атласы содержат восемь направлений с шагом 45° и общей опорной точкой. Карта [IsometricForest](../../sandbox/content/labs/maps/IsometricForest.tscn) использует все три модели через тайлы леса.

Воспроизведение из корня проекта с Blender:

```sh
blender --background --factory-startup --python-exit-code 1 --python tools/generate_terrain_trees.py
```

### Стыкуемые горы

В [каталоге гор](../../sandbox/assets/terrain/mountains/) десять оригинальных GLB с цветом граней. Для каждой модели есть изометрический и верхний атласы по четыре направления для редактора. Рельеф больших фигур формируют протяжённые гребни, плато и низкие осыпи. Внешние рёбра клеток используют общий симметричный профиль для стыковки при поворотах на 90°. Раскладку из тайлов можно посмотреть в [IsometricMountains](../../sandbox/content/labs/maps/IsometricMountains.tscn). Лицензия CC BY 4.0 указана в [инвентаре](cc-by-4.0-files.txt).

```sh
blender --background --factory-startup --python-exit-code 1 --python tools/generate_terrain_mountains.py
```

После замечания о мигании ракетчика добавлен целый лист `sources/rocketeer-walk-exposure-final.png`, подготовленный встроенным image_gen; прежние источники сохранены. Его использует скрипт нормализации. История промптов/замены и текущие SHA-256 находятся в infantry-walk.json. [Сравнение и проверка яркости](../verification/010-terrain-locomotors.md). С N1 headless showcase также загружает соседний terrain.yaml: графика по-прежнему не нужна.

На этапе оружия добавлены инженерная машина, комбинированная пушечно-ракетная башня и основание ДОТа. [Промпты/исходники/SHA-256](weapon-stage-art.json), [техническая нормализация](../../tools/prepare_weapon_art.py). Источники встроенного imagegen сохранены в sources; игровые RGBA нормированы в 1254×1254 с сохранением пропорций и альфы. Базовая гранатомётная пехота временно использует рисунок автоматчика. Headless загружает также weapons.yaml; effects.yaml остаётся визуальным.


N2 добавляет `assets/buildings`: семь зданий, отдельный радар, общие руины, деревья/камни/скалу/обломки, трёхкадровые полосы двери и сварки. [Промпты, исходники, история открытых проёмов и SHA-256](buildings-art.json), [воспроизводимая техническая нормализация](../../tools/prepare_building_art.py) (Pillow). Статические рисунки — RGBA1024² с единым alpha-bbox и fit928 без увеличения; полосы —1536×512 с общей геометрией кадров. Размер в мире задают Model объявления отдельно от физических footprint. Состояния повреждения пока tint, работы — pulse/сварка, разрушения — общий отдельный рисунок. Встроенные двери исходных зданий заменены на открытый проём, поверх которого адаптер рисует закрывающий/открывающий слой. Art не добавляет внешних лицензированных игровых ассетов.

### Торпеда

[Модель торпеды](../../sandbox/assets/effects/naval/torpedo.glb) сделана процедурно в Blender для OpenWarfareRTS. Корпус, пояс, стабилизаторы и винт объединены в один меш с четырьмя материалами. Модель центрирована вдоль продольной оси и направлена носом по −Z. Лицензия CC BY 4.0 указана в [инвентаре](cc-by-4.0-files.txt).

### Спрайт парашюта транспортного самолёта

[Игровой PNG](../../sandbox/assets/effects/transport-aircraft-parachute.png) получен встроенным ImageGen. PNG уменьшен до ширины 512 пикселей с сохранением пропорций и прозрачности.

> Single clean game sprite, isolated open cargo parachute, orthographic isometric three-quarter view from above, expected look of a small RTS sprite. Centered broad khaki/olive canopy with 6 geometric fabric panels, dark crisp silhouette, six thin taut ropes gathering at one bottom center olive harness. Clean flat-shaded vector-like computer illustration with hard-edged silhouette; no texture grain, no vignette, no ambient shading outside the silhouette, no shadows, no matte, no outlines around empty space, no checkerboard, no transparent glow, no objects other than the parachute. Entire image outside the canopy and ropes must be fully transparent alpha 0, including clear negative spaces between the lines. No person, box or words. Sprite reads at 64px.


## Иконки способностей и апгрейдов

Способности классической изометрии используют белые SVG 24×24 из `sandbox/resources/ui/hud`. Иконки ремонта и захвата общие с панелью команд. Иконки апгрейдов запечены в прозрачные PNG 192×192, с отдельными модулями для башен и сенсоров и полными моделями для кормовых изменений, торпедных аппаратов и части наземных апгрейдов. Источники и привязки перечислены в `tools/render_upgrade_icons.py`.

```sh
../GameAssets/general-models/tools/blender.sh -P "$PWD/tools/render_upgrade_icons.py" -- ../GameAssets/general-models
```

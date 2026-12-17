# Состояния юнитов от террейна

`TerrainConditions` назначает именованные состояния по игровому типу клетки под опорной точкой юнита. На склонах, диагональных разрезах и под мостом используется проходимая поверхность, на которой находится юнит. Состояние снимается при выходе с клетки, при погрузке, в транзите и в воздухе. Оно вычисляется из позиции и карты при проверке, поэтому в снимок не требуется добавлять отдельный таймер или копию состояния.

Условие `RequiresCondition` требует все перечисленные имена. `UnlessCondition` запрещает любое из перечисленных имён. Оба списка используют один проверяющий код. Условия доступны скрытности, обнаружению, представлению, [бонусам оружия](weapon-bonuses.md) и [модификаторам урона](veterancy.md). Другие системы могут использовать тот же контракт `ConditionRequirement` и запрос `SimulationWorld.MeetsCondition`.

## Амфибия

```yaml
TerrainConditions:
  Grants:
    water: [afloat]
Presentation:
  Animations: [idle, move, swim-idle, swim]
  States: [swimming]
  ConditionStates:
    swimming: { RequiresCondition: [afloat], Idle: swim-idle, Move: swim }
```

Модель связывает семантические анимации `swim-idle` и `swim` со своими кадрами и эффектами. Можно опустить `Idle` и `Move` и использовать только визуальный статус. Явная команда проигрывания анимации сохраняет приоритет.

## Скрытность

```yaml
TerrainConditions:
  Grants:
    forest: [forest-cover]
Sensors:
  Concealments:
    - { Channel: optical, Counter: forest-camouflage, RequiresCondition: [forest-cover] }
```

Грант `forest-cover` сам по себе даёт только имя. Запись в `Sensors` использует его для оптической скрытности. Детектор с контрмерой `forest-camouflage` может обнаружить юнита по своим правилам. Владелец видит своего юнита.

## Полигон

На карте есть инженер на воде, инженер на суше, разведчики в лесу и на открытом грунте. У сухопутного инженера задан визуальный масштаб 1,2. Чтобы увидеть переходы, прикажите водному инженеру выйти на сушу и выведите лесного разведчика на открытую клетку.

```sh
./tools/dev.sh run --mod=res://content/labs/terrain-conditions-game.yaml --map=labs/maps/terrain-conditions.yaml
```

Пример подключён отдельным манифестом. Его правила доступны для своих определений юнитов. Прототип опирается на разделение источника и потребителя, которое видно у `GrantConditionOnTerrain` и `ConditionalTrait` в OpenRA. [GrantConditionOnTerrain](https://github.com/OpenRA/OpenRA/blob/9636b63eaee62fcb60ef2e896e7985bdf2f1ee68/OpenRA.Mods.Common/Traits/Conditions/GrantConditionOnTerrain.cs) · [ConditionalTrait](https://github.com/OpenRA/OpenRA/blob/9636b63eaee62fcb60ef2e896e7985bdf2f1ee68/OpenRA.Mods.Common/Traits/Conditions/ConditionalTrait.cs)

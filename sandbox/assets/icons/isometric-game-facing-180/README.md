# Тестовый набор иконок: разворот 180°

Сгенерирован командой:

```sh
python3 tools/build_unit_icons.py sandbox/content/isometric/game.yaml --vehicles --facing 180 \
  --output sandbox/assets/icons/isometric-game-facing-180
```

Набор **не подключён** к `content/isometric/game.yaml`. Он показывает ту же технику, что и
`../isometric-game/`, но с направлением `south`: нос смотрит влево-вниз вместо
вправо-вверх. Чтобы поставить вариант в игру, запустите сборку с `--install`:
инструмент заменит предыдущий сгенерированный набор. Одновременно держать оба
набора в манифесте нельзя — Model ID повторяются.

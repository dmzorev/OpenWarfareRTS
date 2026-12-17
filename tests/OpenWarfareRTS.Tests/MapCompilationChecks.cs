using System.Text.Json.Nodes;
using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

internal static class MapCompilationChecks
{
    public static void Run(Action<string, Action> test)
    {
        var topdown = new Lazy<GameManifest>(() => TestContent.Manifest("topdown/game.yaml"));
        var units = new Lazy<UnitCatalog>(() => topdown.Value.LoadUnits());
        static ContentSource Read(string name) => TestContent.Read(name);
        var fixture = new Lazy<MapSource>(() => MapSource.FromM1(Read("maps/fixture.yaml"), units.Value));
        var players = new Dictionary<string, PlayerDefinition> { ["blue"] = new(1, "Blue"), ["red"] = new(2, "Red") };
        static MapSource Copy(MapSource s, MapLayer? terrain = null, MapLayer? visual = null,
            IReadOnlyList<MapSlotSource>? slots = null, IReadOnlyList<MapObjectSource>? objects = null) =>
            new(s.Id, s.IsSkirmish, s.Width, s.Height, terrain ?? s.Terrain, visual ?? s.Visual,
                slots ?? s.Slots, objects ?? s.Objects, s.CellSize);

        test("Maps compiled: static terrain decorations preserve gameplay and round-trip the exact layout", () =>
        {
            var catalog = units.Value;
            var terrain = new MapLayer(["grass", "forest", "mountains"], Enumerable.Range(0, 144)
                .Select(index => index % 12 / 4).ToArray());
            var source = new MapSource("decoration-check", false, 12, 12, terrain, terrain, fixture.Value.Slots,
                [new("rifle", "rifleman", new(1536, 1536), "blue")]);
            var plain = MapCompiler.Compile(source, catalog);
            var decorated = MapCompiler.Compile(TerrainDecoration.Apply(source, catalog, 41), catalog);
            var restored = MapCompiler.Read(new("decorated map", decorated.Write()), catalog);
            var trees = decorated.Source.Decorations.Where(item => !TerrainDecoration.IsMountainPiece(item.Variant)).ToArray();
            NavigationChecks.Check(trees.Select(item => item.Variant).Distinct().Count() == 3 &&
                trees.All(item => item.Scale is >= 0.85 and <= TerrainDecoration.MaximumTreeScale) &&
                trees.Any(item => item.Scale > 1.15) &&
                trees.Select(item => item.Direction).Distinct().Count() == TerrainDecoration.DirectionCount &&
                decorated.DataFingerprint != plain.DataFingerprint && decorated.GameplayFingerprint == plain.GameplayFingerprint &&
                restored.Write() == decorated.Write() && restored.Map.Decorations.SequenceEqual(decorated.Source.Decorations),
                "Visual placement changed gameplay or lost variants during serialization.");
            var reskinned = MapCompiler.Compile(TerrainDecoration.Apply(plain.Source, catalog, 42), catalog);
            NavigationChecks.Check(reskinned.GameplayFingerprint == plain.GameplayFingerprint &&
                !reskinned.Map.Decorations.SequenceEqual(restored.Map.Decorations), "Changing the seed did not affect just the layout.");
            using var originalWorld = plain.Map.Prepare(players).CreateWorld();
            using var decoratedWorld = restored.Map.Prepare(players).CreateWorld();
            for (int tick = 0; tick < 8; tick++) { originalWorld.Step(); decoratedWorld.Step(); }
            NavigationChecks.Check(originalWorld.Report() == decoratedWorld.Report(), "Decoration changed simulation state.");

            var manual = new GridCell(2, 1);
            var exclusion = new GridCell(5, 1);
            var edited = MapCompiler.Compile(TerrainDecoration.Apply(source, catalog, 41,
                new Dictionary<GridCell, string> { [manual] = "cliff", [exclusion] = TerrainDecoration.Excluded },
                scales: new Dictionary<GridCell, double> { [manual] = 1.4 }, directions: new Dictionary<GridCell, int> { [manual] = 6 }), catalog);
            NavigationChecks.Check(edited.Map.Decorations.Single(item => item.Cell == manual) == new MapDecoration(manual, "cliff", 1.4, 6) &&
                edited.Map.Decorations.All(item => item.Cell != exclusion) &&
                edited.Map.TerrainAt(manual.X, manual.Y) == "mountains" && plain.Map.TerrainAt(manual.X, manual.Y) == "grass" &&
                edited.GameplayFingerprint != plain.GameplayFingerprint, "A manual stamp or the exclusion lost priority.");
            var scaledActor = MapCompiler.Compile(Copy(source, objects: [source.Objects[0] with { Scale = 1.5 }]), catalog);
            var scaledAgain = MapCompiler.Read(new("scaled object", scaledActor.Write()), catalog);
            using var scaledWorld = scaledAgain.Map.Prepare(players).CreateWorld();
            using var unscaledWorld = plain.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(scaledAgain.Map.Prepare(players).ObjectScales[new(1)] == 1.5 &&
                scaledAgain.GameplayFingerprint == plain.GameplayFingerprint && scaledAgain.DataFingerprint != plain.DataFingerprint &&
                scaledWorld.Report() == unscaledWorld.Report(), "Object scale affected simulation or was lost.");
        });

        test("Maps compiled: YAML terrain artwork blends corners and preserves authored visual tiles and gameplay", () =>
        {
            var catalog = units.Value;
            const int size = 10;
            var terrain = new int[size * size];
            for (int y = 1; y <= 7; y++) terrain[y * size + 4] = 1;
            terrain[size + 7] = 1;
            terrain[8 * size + 7] = 2;
            var visuals = (int[])terrain.Clone();
            visuals[2 * size + 3] = 3;
            var source = new MapSource("artwork", false, size, size, new(["grass", "road", "forest"], terrain),
                new(["grass", "road", "forest", "hand-painted"], visuals), [], []);
            var yaml = new ContentSource("artwork.yaml", """
                Version: 1
                Transitions:
                  - Base: grass
                    Accent: road
                    Atlas: test-edge
                    Fill: concrete
                    Variants:
                      9: {test-east-smooth: 3, test-east-straight: 1}
                Variations:
                  grass: {Chance: 100, Brushes: {grass-dry: 1}}
                Forest: {Chance: 100, Brushes: {trees-small: 1}}
                """);
            var palette = TerrainArtwork.Load(yaml, catalog.Locomotion!);
            var locks = new HashSet<GridCell> { new(3, 5) };
            var prepared = TerrainDecoration.Apply(source, catalog, 41, artwork: palette, lockedArtwork: locks);
            var compiled = MapCompiler.Compile(prepared, catalog);
            var plain = MapCompiler.Compile(source, catalog);
            var map = compiled.Map;
            NavigationChecks.Check(map.VisualAt(3, 3) == "test-edge-06" && map.VisualAt(4, 3) == "concrete" &&
                map.VisualAt(5, 3) is "test-east-smooth" or "test-east-straight" && map.VisualAt(7, 1) == "test-edge-16" &&
                map.VisualAt(0, 0) == "grass-dry" && map.VisualAt(3, 2) == "hand-painted" && map.VisualAt(3, 5) == "grass" &&
                map.Decorations.Single().Variant == "trees-small" &&
                compiled.GameplayFingerprint == plain.GameplayFingerprint && compiled.DataFingerprint != plain.DataFingerprint &&
                TerrainDecoration.Apply(source, catalog, 41, artwork: palette, lockedArtwork: locks).Write() == prepared.Write(),
                "Terrain artwork changed gameplay, lost an authored tile or chose the wrong corner brush.");
        });

        test("Maps compiled: relief foliage keeps the terrain identity and stays off slopes and cliff cells", () =>
        {
            var catalog = units.Value;
            var terrain = new MapLayer(["grass", "forest", "mountains"], [0, 0, 0, 0, 0, 1, 1, 2, 0, 0, 0, 0]);
            var surfaces = new MapSurfaceCell[12];
            surfaces[5] = new(1024);
            surfaces[6] = new(896, RiseX: -256);
            surfaces[7] = new(1024);
            var source = new MapSource("terrace-forest", false, 4, 3, terrain, terrain, [], [], surface: surfaces);
            var grove = new GridCell(1, 1);
            var decorated = TerrainDecoration.Apply(source, catalog, 41,
                new Dictionary<GridCell, string> { [grove] = "tree-pine" });
            var baseline = MapCompiler.Compile(source, catalog);
            var compiled = MapCompiler.Compile(decorated, catalog);
            NavigationChecks.Check(compiled.Map.Decorations.Single().Cell == grove &&
                compiled.Map.Grid.SurfaceAt(compiled.Map.Grid.Index(grove)).Elevation == 1024 &&
                compiled.Map.Grid.IsCliff(7) && compiled.GameplayFingerprint == baseline.GameplayFingerprint &&
                compiled.DataFingerprint != baseline.DataFingerprint, "Decorating relief changed gameplay or placed scenery on a wall or ramp.");
            NavigationChecks.Reject<ContentException>(() => TerrainDecoration.Apply(source, catalog, null,
                new Dictionary<GridCell, string> { [new(2, 1)] = "trees" }));
        });

        test("Maps compiled: connecting mountain footprints are packed, rotated and validated", () =>
        {
            var catalog = units.Value;
            const int size = 10;
            var lane = Enumerable.Range(0, size).Select(y => new GridCell(4, y)).ToHashSet();
            var terrain = new MapLayer(["grass", "mountains"], Enumerable.Range(0, size * size)
                .Select(i => lane.Contains(new(i % size, i / size)) ? 0 : 1).ToArray());
            MapSource Source(MapLayer layer, params MapDecoration[] decorations) =>
                new("mountain-check", false, size, size, layer, layer, [], [], decorations: decorations);
            var baseMap = MapCompiler.Compile(Source(terrain), catalog);
            var auto = MapCompiler.Compile(TerrainDecoration.Apply(baseMap.Source, catalog, 41), catalog);
            var repeated = MapCompiler.Compile(TerrainDecoration.Apply(baseMap.Source, catalog, 41), catalog);
            var occupied = new Dictionary<GridCell, MapDecoration>();
            foreach (var piece in auto.Map.Decorations)
                foreach (var offset in TerrainDecoration.Footprint(piece.Variant, piece.Direction))
                    occupied.Add(new(piece.Cell.X + offset.X, piece.Cell.Y + offset.Y), piece);
            NavigationChecks.Check(occupied.Count == size * size - lane.Count && !occupied.Keys.Any(lane.Contains) &&
                auto.Map.Decorations.Select(piece => TerrainDecoration.Footprint(piece.Variant, piece.Direction).Length).Max() == 24 &&
                occupied.Any(cell => occupied.TryGetValue(new(cell.Key.X + 1, cell.Key.Y), out var neighbor) && neighbor != cell.Value) &&
                auto.Write() == repeated.Write() && auto.GameplayFingerprint == baseMap.GameplayFingerprint,
                "The mountains changed gameplay or left an overlap, gap or nondeterministic placement.");

            var grass = new MapLayer(["grass"], new int[size * size]);
            var anchor = new GridCell(3, 3);
            var underPeak = new GridCell(2, 4);
            var missingCorner = new GridCell(2, 5);
            var stamps = new Dictionary<GridCell, string> { [anchor] = "mountain-peak" };
            var turns = new Dictionary<GridCell, int> { [anchor] = 2 };
            var stamped = MapCompiler.Compile(TerrainDecoration.Apply(Source(grass), catalog, null, stamps, directions: turns), catalog);
            NavigationChecks.Check(stamped.Map.Decorations.Single() == new MapDecoration(anchor, "mountain-peak", 1, 2) &&
                stamped.Source.Terrain.Cells.Count(i => i == 1) == 5 && stamped.Map.TerrainAt(underPeak.X, underPeak.Y) == "mountains" &&
                stamped.Map.TerrainAt(missingCorner.X, missingCorner.Y) == "grass", "The stamp painted the wrong rotated cells.");
            stamps[underPeak] = TerrainDecoration.Excluded;
            NavigationChecks.Reject<ContentException>(() => TerrainDecoration.Apply(Source(grass), catalog, 41, stamps, directions: turns));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(
                Source(stamped.Source.Terrain, stamped.Map.Decorations[0], new(underPeak, "mountain-shoulder")), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(terrain, new MapDecoration(new(9, 0), "mountain-ridge")), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(terrain, new MapDecoration(new(3, 0), "mountain-ridge")), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(terrain, new MapDecoration(new(0, 0), "mountain-ridge", 1, 1)), catalog));
        });

        test("Maps compiled: authored concrete highways link by their own adjacency with decoration disabled", () =>
        {
            var catalog = units.Value;
            const int size = 8;
            var ground = new MapLayer(["road"], new int[size * size]);
            var route = new HashSet<GridCell> { new(1, 2), new(2, 2), new(3, 2), new(4, 2),
                new(3, 1), new(3, 3), new(4, 3), new(4, 1) };
            var cells = Enumerable.Range(0, size * size).Select(i => route.Contains(new(i % size, i / size)) ? 1 : 0).ToArray();
            MapSource Source(MapLayer visual) => new("concrete-highway", false, size, size, ground, visual, [], []);
            var plain = MapCompiler.Compile(Source(new(["concrete"], new int[cells.Length])), catalog);
            var authored = Source(new(["concrete", TerrainArtwork.HighwayMarker], cells));
            var compiled = MapCompiler.Compile(authored, catalog);
            var restored = MapCompiler.Read(new("highway.ortmap.json", compiled.Write()), catalog);
            var map = compiled.Map;
            NavigationChecks.Check(map.VisualAt(1, 2) == "highway-02" && map.VisualAt(2, 2) == "highway-10" &&
                map.VisualAt(3, 2) == "highway-15" && map.VisualAt(4, 2) == "highway-13" &&
                map.VisualAt(3, 3) == "highway-03" && map.VisualAt(4, 3) == "highway-09" &&
                map.VisualAt(5, 2) == "concrete" && map.TerrainAt(3, 2) == "road" &&
                compiled.GameplayFingerprint == plain.GameplayFingerprint && restored.Write() == compiled.Write(),
                "The highway lost a connection, painted over plain concrete or changed gameplay.");

            cells[2 + 2 * size] = 0;
            var erased = MapCompiler.Compile(Source(new(["concrete", TerrainArtwork.HighwayMarker], cells)), catalog);
            NavigationChecks.Check(erased.Map.VisualAt(1, 2) == "highway-00" && erased.Map.VisualAt(3, 2) == "highway-07" &&
                erased.Map.VisualAt(2, 2) == "concrete", "Removing a highway tile did not rebuild the two neighboring connections.");

            cells[3 + 2 * size] = cells[3 + 3 * size] = 2;
            var marked = MapCompiler.Compile(Source(new(["concrete", TerrainArtwork.HighwayMarker, TerrainArtwork.MarkedHighwayMarker], cells)), catalog);
            NavigationChecks.Check(marked.Map.VisualAt(3, 2) == "highway-marked-07" &&
                marked.Map.VisualAt(3, 3) == "highway-marked-03" && marked.Map.VisualAt(4, 3) == "highway-09" &&
                marked.GameplayFingerprint == plain.GameplayFingerprint,
                "Marked turns and junctions must link to the ordinary highway with identical gameplay.");
        });

        test("Maps compiled: natural brushes choose the actual neighboring terrain while concrete keeps a straight border", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var artwork = TerrainArtwork.Load(manifest.ReadTerrainArtwork()!, catalog.Locomotion!);
            const int size = 12;
            string[] rows = ["gggggggggggg", "gggggggggggg", "rrrrrrrrrrrr", "gggggggggggg", "ggwwmmmggggg", "ggwwmmmggggg",
                "ggwwmmmggggg", "gggggggggggg", "ggffffggssss", "ggffffggssss", "gggggggggggg", "gggggggggggg"];
            string[] ids = ["grass", "road", "water", "mud", "forest", "swamp"];
            var cells = rows.SelectMany(row => row.Select(id => "grwmfs".IndexOf(id))).ToArray();
            var ground = new MapLayer(ids, cells);
            var source = new MapSource("natural-boundaries", false, size, size, ground, ground, [], []);
            var map = MapCompiler.Compile(TerrainDecoration.Apply(source, catalog, 41, artwork: artwork), catalog).Map;
            NavigationChecks.Check(Enumerable.Range(0, size).All(x =>
                    map.VisualAt(x, 2) == "concrete" && map.VisualAt(x, 1) == "grass") &&
                map.VisualIds.Any(id => id.StartsWith("water-grass-", StringComparison.Ordinal)) &&
                map.VisualIds.Any(id => id.StartsWith("water-mud-", StringComparison.Ordinal)) &&
                map.VisualIds.Any(id => id.StartsWith("grass-mud-", StringComparison.Ordinal)) &&
                map.VisualIds.Any(id => id.StartsWith("grass-forest-", StringComparison.Ordinal)) &&
                map.VisualIds.Any(id => id.StartsWith("grass-swamp-", StringComparison.Ordinal)) &&
                map.GameplayFingerprint == MapCompiler.Compile(source, catalog).GameplayFingerprint,
                "Unexpected natural brush palette: " + string.Join(", ", map.VisualIds));
        });

        test("Maps compiled: short concrete corners bevel and broad or long corners stay square", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var artwork = TerrainArtwork.Load(manifest.ReadTerrainArtwork()!, catalog.Locomotion!);
            const int size = 14;
            var cells = new int[size * size];
            GridCell[] paved = [new(3,3), new(4,3), new(5,3), new(3,4),
                new(8,3), new(9,3), new(10,3), new(8,4), new(8,5),
                new(3,8), new(4,8), new(3,9), new(4,9)];
            foreach (var cell in paved) cells[cell.Y * size + cell.X] = 1;
            var terrain = new MapLayer(["grass", "road"], cells);
            var source = new MapSource("concrete-bevels", false, size, size, terrain, new(["grass", "concrete"], cells), [], []);
            var compiled = MapCompiler.Compile(artwork.Apply(source, 41), catalog);
            var locked = MapCompiler.Compile(artwork.Apply(source, 41, new HashSet<GridCell> { new(3, 3) }), catalog);
            NavigationChecks.Check(compiled.Map.VisualAt(3, 3) == "concrete-bevel-01" && compiled.Map.VisualAt(3, 4) == "concrete-bevel-12" &&
                compiled.Map.VisualAt(8, 3) == "concrete" && compiled.Map.VisualAt(3, 8) == "concrete" &&
                locked.Map.VisualAt(3, 3) == "concrete" && compiled.GameplayFingerprint == locked.GameplayFingerprint &&
                compiled.Map.TerrainAt(3, 3) == "road", "A bevel ignored the corner size, an authored surface or the gameplay type.");
        });

        test("Maps compiled: wide highways share lane markings and meet narrow highway over the same ground", () =>
        {
            var catalog = units.Value;
            const int size = 10;
            var terrain = new MapLayer(["road"], new int[size * size]);
            var visual = new int[size * size];
            for (int x = 1; x <= 8; x++)
                for (int y = 2; y <= (x <= 5 ? 4 : 3); y++)
                    visual[y * size + x] = 1;
            visual[3 * size] = 2;
            var source = new MapSource("wide-highway", false, size, size, terrain,
                new(["concrete", TerrainArtwork.WideHighwayMarker, TerrainArtwork.HighwayMarker], visual), [], []);
            var compiled = MapCompiler.Compile(source, catalog);
            NavigationChecks.Check(compiled.Map.VisualAt(3, 2) == "highway-wide-14-04" &&
                compiled.Map.VisualAt(3, 3) == "highway-wide-15-05" && compiled.Map.VisualAt(3, 4) == "highway-wide-11-01" &&
                compiled.Map.VisualAt(7, 3) == "highway-wide-11-01" && compiled.Map.VisualAt(0, 3) == "highway-02" &&
                compiled.Map.VisualAt(1, 3) == "highway-wide-15-05" && compiled.Map.TerrainAt(1, 3) == "road" &&
                MapCompiler.Read(new("wide.ortmap.json", compiled.Write()), catalog).Write() == compiled.Write(),
                "The road width, lane markings or join between subtypes did not survive compilation.");
        });

        test("Maps compiled: large mountain shapes leave their passages and coves open in every rotation", () =>
        {
            var catalog = units.Value;
            (string Variant, int Width, int Height, int Count)[] shapes =
            [
                ("mountain-range", 6, 6, 36), ("mountain-plateau", 6, 4, 24), ("mountain-saddle", 6, 2, 12),
                ("mountain-apron", 4, 2, 8), ("mountain-elbow", 5, 4, 14), ("mountain-cirque", 5, 5, 19)
            ];
            const int size = 14;
            var anchor = new GridCell(6, 6);
            foreach (var (variant, width, height, count) in shapes)
            {
                var canonical = TerrainDecoration.Footprint(variant, 0).ToArray();
                NavigationChecks.Check(canonical.Length == count && canonical.Max(c => c.X) == width - 1 &&
                    canonical.Max(c => c.Y) == height - 1, $"{variant} has an unexpected footprint.");
                for (int direction = 0; direction < TerrainDecoration.DirectionCount; direction += 2)
                {
                    var cells = new int[size * size];
                    foreach (var cell in TerrainDecoration.Footprint(variant, direction))
                        cells[(anchor.Y + cell.Y) * size + anchor.X + cell.X] = 1;
                    var terrain = new MapLayer(["grass", "mountains"], cells);
                    var source = new MapSource("large-mountain-shape", false, size, size, terrain, terrain, [], []);
                    var generated = TerrainDecoration.Apply(source, catalog, 41);
                    NavigationChecks.Check(generated.Decorations.Count == 1 && generated.Decorations[0].Variant == variant &&
                        generated.Terrain.Cells.SequenceEqual(source.Terrain.Cells), $"Could not fill rotated {variant} without painting its opening.");
                }
            }
            var slope = new int[size * size];
            for (int y = 4; y <= 5; y++)
                for (int x = 4; x <= 7; x++) slope[y * size + x] = 1;
            slope[6 * size + 4] = slope[6 * size + 7] = 1;
            var edge = new MapLayer(["grass", "mountains"], slope);
            var foothill = new MapSource("mountain-apron-transition", false, size, size, edge, edge, [], []);
            var apron = TerrainDecoration.Apply(foothill, catalog, 41).Decorations.Single(item => item.Variant == "mountain-apron");
            NavigationChecks.Check(apron.Direction == 4 && apron.Cell == new GridCell(7, 5),
                "The rocky slope did not face the open side of the formation.");
        });

        test("Maps compiled: v2 initial HP, local health variants, and rotated footprints survive read and world initialization", () =>
        {
            var catalog = units.Value;
            var source = fixture.Value;
            var variant = new MapHealthVariant("veteran", 180);
            MapObjectSource[] objects =
            [
                new("full", "rifleman", new(1024, 1024), "blue"),
                new("wounded", "rifleman", new(3072, 1024), "blue", InitialHealth: 35),
                new("veteran", "rifleman", new(5120, 1024), "blue", HealthVariant: variant),
                new("second-veteran", "rifleman", new(7168, 1024), "red", InitialHealth: 90, HealthVariant: variant),
                new("rotated", "power-plant", new(4096, 5632), "neutral", QuarterTurns: 1)
            ];
            var grass = new MapLayer(["grass"], new int[144]);
            var input = new MapSource("initial-properties", false, 12, 12, grass, grass, source.Slots, objects);
            var compiled = MapCompiler.Compile(MapSource.Read(new("v2 source", input.Write())), catalog);
            var restored = MapCompiler.Read(new("v2 artifact", compiled.Write()), catalog);
            using var world = compiled.Map.Prepare(players).CreateWorld(1);
            using var otherWorld = restored.Map.Prepare(players).CreateWorld(4);
            var poses = new EntityPose[objects.Length];
            world.CopyPoses(poses);
            NavigationChecks.Check(world.Report() == otherWorld.Report() && poses.Select(p => p.Health).Take(4).SequenceEqual(new[] { 100, 35, 180, 90 }),
                "Initial HP changed on serialization or across workers.");
            var effective = restored.Map.Catalog;
            int veteran = poses[2].UnitType;
            NavigationChecks.Check(poses[0].UnitType == poses[1].UnitType && veteran == poses[3].UnitType && veteran == catalog.Units.Count &&
                effective.Units.Take(veteran).SequenceEqual(catalog.Units) && effective.Units[veteran].MaxHealth == 180 &&
                effective.Presentations[veteran].Model == catalog.Presentations[poses[0].UnitType].Model &&
                compiled.ContentFingerprint == catalog.Summary.Fingerprint && compiled.EffectiveContentFingerprint != compiled.ContentFingerprint,
                "Variant did not preserve catalog indices, isolate base health or inherit presentation.");
            var grid = world.NavigationGrid!;
            NavigationChecks.Check(poses[4].QuarterTurns == 1 && poses[4].Presentation.BodyFacing == FacingDirection.FromQuarterTurns(1) &&
                grid.IsBlocked(grid.Index(new(3, 4))) && grid.IsBlocked(grid.Index(new(4, 6))) && !grid.IsBlocked(grid.Index(new(5, 5))),
                "Rotated footprint or facing was not initialized.");
            MapSource Replace(int index, MapObjectSource value) =>
                Copy(input, objects: objects.Select((ob, i) => i == index ? value : ob).ToArray());
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Replace(1, objects[1] with { InitialHealth = 101 }), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Replace(1, objects[1] with { InitialHealth = 0 }), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Replace(1, objects[1] with { QuarterTurns = 1 }), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Replace(3, objects[3] with { HealthVariant = variant with { MaxHealth = 190 } }), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Replace(3, objects[3] with { Type = "tank" }), catalog));
            var invalid = MapCompiler.Compile(Replace(4, objects[4] with { QuarterTurns = 0 }), catalog);
            NavigationChecks.Reject<ContentException>(() => invalid.Map.Prepare(players).CreateWorld());
            var updatedHp = MapCompiler.Compile(Replace(1, objects[1] with { InitialHealth = 36 }), catalog);
            using var altered = updatedHp.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(updatedHp.GameplayFingerprint != compiled.GameplayFingerprint &&
                updatedHp.EffectiveContentFingerprint == compiled.EffectiveContentFingerprint &&
                altered.Report().StateHash != world.Report().StateHash, "Initial HP must participate in gameplay and tick-zero identity.");
            var bad = JsonNode.Parse(compiled.Write())!;
            bad["effectiveContentFingerprint"] = compiled.ContentFingerprint;
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("v2 bad effective fingerprint", bad.ToJsonString()), catalog));
        });

        test("Maps compiled: airborne starts use cruise clearance over the spawn surface", () =>
        {
            var catalog = units.Value;
            var grass = new MapLayer(["grass"], new int[64]);
            var map = MapCompiler.Compile(new MapSource("airborne", true, 8, 8, grass, grass,
                [new("west", new(2048, 2048))], [], surface: Enumerable.Repeat(new MapSurfaceCell(1280, 0, 0), 64).ToArray()), catalog).Map;
            var slots = new Dictionary<string, PlayerDefinition> { ["west"] = new(1, "West") };
            static StartingSet Load(string type, string flag) => StartingSet.Load(new("flight-start.yaml",
                $"version: 1\nid: flight\ncredits: 0\nunits: [{{type: {type}, offset: [0, 512], airborne: {flag}}}]"));
            var set = Load("tiltrotor", "true");
            using var world = map.Prepare(slots, set).CreateWorld();
            var poses = new EntityPose[1];
            world.CopyPoses(poses);
            int cruise = catalog.Units[poses[0].UnitType].Flight!.CruiseAltitude;
            NavigationChecks.Check(poses[0].Flight.Airborne && poses[0].Current == new WorldPosition(2048, 2560, 1280 + cruise) &&
                set.Fingerprint != Load("tiltrotor", "false").Fingerprint, "Invalid airborne placement or fingerprint.");
            NavigationChecks.Reject<ContentException>(() => map.Prepare(slots, Load("rifleman", "true")));
            NavigationChecks.Reject<ContentException>(() => Load("tiltrotor", "maybe"));
        });

        test("Maps compiled: v3 diagonal relief preserves exact start and object heights", () =>
        {
            var catalog = units.Value;
            var grass = new MapLayer(["grass"], new int[64]);
            var cells = Enumerable.Range(0, 64).Select(i => new MapSurfaceCell(1920 + i % 8 * 128 - i / 8 * 256, 128, -256)).ToArray();
            MapSource Source(MapSurfaceCell[] surface) => new("relief", true, 8, 8, grass, grass,
                [new("west", new(1536, 1792))], [new("scout", "rifleman", new(5632, 2432), "neutral", InitialHealth: 35)], surface: surface);
            var compiled = MapCompiler.Compile(MapSource.Read(new("relief", Source(cells).Write())), catalog);
            var restored = MapCompiler.Read(new("relief artifact", compiled.Write()), catalog);
            var set = StartingSet.Load(new("relief starts",
                "version: 1\nid: scout\ncredits: 0\nunits: [{ type: rifleman, offset: [0, 512] }]"));
            using var world = restored.Map.Prepare(new Dictionary<string, PlayerDefinition> { ["west"] = new(1, "West") }, set).CreateWorld();
            var poses = new EntityPose[2];
            world.CopyPoses(poses);
            NavigationChecks.Check(restored.Source.Surface!.SequenceEqual(cells) &&
                restored.Map.Grid.SurfaceAt(0).Slope == 287 &&
                restored.Map.StartPosition("west") == new WorldPosition(1536, 1792, 1728) &&
                poses[0].Current == new WorldPosition(1536, 2304, 1600) &&
                poses[1].Current == new WorldPosition(5632, 2432, 2080) && poses[1].Health == 35,
                "Surface, exact start offsets or v2-compatible initial HP were lost.");

            var tampered = JsonNode.Parse(compiled.Write())!;
            tampered["map"]!["surface"]![0]![0] = 1921;
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("tampered surface", tampered.ToJsonString()), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(cells[..^1]), catalog));
            cells[0] = new(1048576, RiseX: 256, RiseY: 256);
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(cells), catalog));
        });

        test("Maps compiled: whole cliff cells use the authored crest and reject old cliff cuts", () =>
        {
            var catalog = LiveContent.Manifest("topdown/game.yaml").LoadUnits();
            var grass = new MapLayer(["grass"], new int[4]);
            var ground = new MapLayer(["grass", "mountains"], [1, 0, 0, 0]);
            var cells = new MapSurfaceCell[4];
            MapSource Source() => new("cliffs", false, 2, 2, ground, grass, [], [], surface: cells);
            var flat = MapCompiler.Compile(Source(), catalog);
            NavigationChecks.Check(!flat.Map.Grid.HasCliffs && flat.Map.Grid.FlightObstacleHeight(0) > 0,
                "A flat authored surface disabled clearance for decorative mountains.");
            cells[0] = new(1024);
            var cliff = MapCompiler.Compile(Source(), catalog);
            var restored = MapCompiler.Read(new("cliff map", cliff.Write()), catalog);
            var grid = restored.Map.Grid;
            NavigationChecks.Check(flat.GameplayFingerprint != cliff.GameplayFingerprint && restored.Write() == cliff.Write() &&
                grid.IsCliff(0) && grid.IsBlocked(0) && grid.SurfaceAt(0).Elevation == 1024 && grid.FlightObstacleHeight(0) == 0,
                "The authored cliff was lost, or the flight obstacle offset was added again.");
            cells[0] = new(1024, RiseX: 128);
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(), catalog));
            cells[1] = new(0, Cut: new(OpenWarfareRTS.Core.Navigation.SurfaceCorner.SouthEast, 1024), UpperTerrainId: "mud");
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(), catalog));
        });

        test("Maps compiled: v5 split terrain round-trips and keeps upper artwork outside gameplay identity", () =>
        {
            var catalog = units.Value;
            var grass = new MapLayer(["grass"], new int[4]);
            var cells = new MapSurfaceCell[4];
            MapSource Source() => new("shore", false, 2, 2, grass, grass, [], [], surface: cells);
            cells[0] = new(0, Cut: new(OpenWarfareRTS.Core.Navigation.SurfaceCorner.NorthEast, 0), UpperTerrainId: "water", UpperVisualId: "water");
            var shore = MapCompiler.Compile(MapSource.Read(new("shore source", Source().Write())), catalog);
            var restored = MapCompiler.Read(new("shore compiled", shore.Write()), catalog);
            NavigationChecks.Check(restored.Write() == shore.Write() && restored.Map.UpperVisualAt(0, 0) == "water" &&
                restored.Map.TerrainIds.Contains("water"), "Split ground or its upper artwork did not round-trip.");
            cells[0] = cells[0] with { UpperVisualId = "river" };
            var art = MapCompiler.Compile(Source(), catalog);
            cells[0] = cells[0] with { UpperTerrainId = "mud" };
            var gameplay = MapCompiler.Compile(Source(), catalog);
            NavigationChecks.Check(shore.GameplayFingerprint == art.GameplayFingerprint && shore.DataFingerprint != art.DataFingerprint &&
                art.GameplayFingerprint != gameplay.GameplayFingerprint, "The two upper IDs contributed to the wrong fingerprints.");
            cells[0] = cells[0] with { UpperTerrainId = "unknown" };
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(), catalog));
            cells[0] = cells[0] with { UpperTerrainId = "grass" };
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(), catalog));
            cells[0] = cells[0] with { UpperTerrainId = "water", Cut = default };
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Source(), catalog));
        });

        test("Maps compiled: live YAML and compiled maps agree on every journal tick", () =>
        {
            var catalog = units.Value;
            foreach (string path in new[] { "fixture", "skirmish", "crossroads", "riverside-station" })
            {
                var input = Read($"maps/{path}.yaml");
                var legacy = GameMap.Load(input, catalog);
                var compiled = MapCompiler.Compile(MapSource.Read(new("source.mapsource.json", MapSource.FromM1(input, catalog).Write())), catalog);
                var loaded = GameMap.Load(new("test.ortmap.json", compiled.Write()), catalog);
                var assignments = legacy.Slots.Select((id, i) => (id, player: new PlayerDefinition((uint)i + 1, "Player " + (i + 1))))
                    .ToDictionary(p => p.id, p => p.player);
                var set = legacy.IsSkirmish ? StartingSet.Load(Read(TestContent.DefaultStartSet)) : null;
                using var first = legacy.Prepare(assignments, set, 77).CreateWorld(1);
                using var second = loaded.Prepare(assignments.Reverse().ToDictionary(), set, 77).CreateWorld(4);
                for (int tick = 0; tick <= 32; tick++)
                {
                    NavigationChecks.Check(first.Report() == second.Report(), $"Compiled map diverged at {path}/{tick}.");
                    if (tick == 32) break;
                    WorldCommand[] commands = tick == 0 ? [new(1, 0, 1, CommandKind.MoveAll, Position: new(12288, 6144))] : [];
                    first.Step(commands); second.Step(commands);
                }
                NavigationChecks.Check(loaded.Grid.Width == legacy.Grid.Width && loaded.VisualIds.SequenceEqual(legacy.VisualIds), "Map layers changed.");
                for (int y = 0; y < legacy.Grid.Height; y++) for (int x = 0; x < legacy.Grid.Width; x++)
                    NavigationChecks.Check(legacy.TerrainAt(x, y) == loaded.TerrainAt(x, y) && legacy.VisualAt(x, y) == loaded.VisualAt(x, y), "Cell data changed.");
            }
        });

        test("Maps compiled: installed bridge decks round-trip, connect their banks and close independently", () =>
        {
            var live = LiveContent.Manifest("isometric/game.yaml");
            var rules = live.LoadUnits();
            foreach (var (file, count) in new[] { ("labs/maps/riverside-station.yaml", 2), ("isometric/maps/lake-escarpment.mapsource.json", 4) })
            {
                var input = LiveContent.Read(file);
                var source = file.EndsWith(".yaml", StringComparison.Ordinal) ? MapSource.FromM1(input, rules) : MapSource.Read(input);
                var compiled = MapCompiler.Compile(MapSource.Read(new("bridge source", source.Write())), rules);
                var loaded = MapCompiler.Read(new("bridge artifact", compiled.Write()), rules);
                bool suspension = count == 4;
                if (suspension)
                {
                    var plain = new MapSource(source.Id, source.IsSkirmish, source.Width, source.Height, source.Terrain,
                        source.Visual, source.Slots, source.Objects.Select(obj => obj.Bridge is { } deck
                            ? obj with { Bridge = deck with { Suspension = false } } : obj).ToArray(),
                        source.CellSize, source.Origin, source.Surface, source.Decorations);
                    var standard = MapCompiler.Compile(plain, rules);
                    NavigationChecks.Check(standard.GameplayFingerprint == compiled.GameplayFingerprint &&
                        standard.DataFingerprint != compiled.DataFingerprint, "Suspension artwork changed bridge gameplay.");
                }
                var assignments = loaded.Map.Slots.Take(2).Select((slot, i) => (slot, player: new PlayerDefinition((uint)i + 1, $"Player {i + 1}")))
                    .ToDictionary(item => item.slot, item => item.player);
                var set = StartingSet.Load(LiveContent.Read(live.Settings.Match.DefaultStartSet));
                var match = loaded.Map.Prepare(assignments, set);
                using var world = match.CreateWorld(4);
                NavigationChecks.Check(match.Bridges.Count == count && compiled.Write() == loaded.Write(), $"Bridge data changed in {file}.");
                var grid = world.NavigationGrid!;
                var infantry = rules.Units.Single(unit => unit.Id == "rifleman");
                var resolver = new DestinationResolver(grid, infantry.Locomotor);
                byte road = rules.Locomotion!.TerrainIndex("road");
                foreach (var (id, deck) in match.Bridges)
                {
                    int x = deck.X * grid.CellSize, y = deck.Y * grid.CellSize;
                    int offset = deck.Width * grid.CellSize / 2, end = deck.Length * grid.CellSize, half = grid.CellSize / 2;
                    var start = deck.AlongY ? new WorldPosition(x + offset, y) : new WorldPosition(x, y + offset);
                    var delta = deck.AlongY ? new WorldPosition(0, half) : new WorldPosition(half, 0);
                    var finish = deck.AlongY ? start with { Y = y + end } : start with { X = x + end };
                    var from = new WorldPosition(start.X - delta.X, start.Y - delta.Y);
                    var to = new WorldPosition(finish.X + delta.X, finish.Y + delta.Y);
                    int level = grid.SurfaceAt(grid.Index(new(deck.X, deck.Y))).Elevation;
                    NavigationChecks.Check(deck.Suspension == suspension && (!suspension || level == 4096),
                        $"Bridge {id.Value} lost its style or clearance in {file}.");
                    NavigationChecks.Check(world.TryGetBridge(id, out bool open) && open &&
                        deck.Cells().All(cell => !grid.IsBlocked(grid.Index(cell)) && grid.TerrainAt(grid.Index(cell)) == road) &&
                        grid.SurfaceElevationAt(grid.CellAt(from), start.X, start.Y) == level &&
                        grid.SurfaceElevationAt(grid.CellAt(to), finish.X, finish.Y) == level &&
                        resolver.CanReach(from, to),
                        $"Bridge {id.Value} did not open a continuous road in {file}.");
                }
                var (first, firstDeck) = match.Bridges[0];
                world.Step([new(1, 0, 1, CommandKind.Destroy, Entity: first)]);
                NavigationChecks.Check(world.TryGetBridge(first, out bool stillOpen) && !stillOpen &&
                    firstDeck.Cells().All(cell => world.NavigationGrid!.IsBlocked(grid.Index(cell))) &&
                    match.Bridges.Skip(1).All(bridge => world.TryGetBridge(bridge.Actor, out bool otherOpen) && otherOpen),
                    $"Closing one bridge affected another in {file}.");
            }
        });

        test("Maps shipped: Tunnel Divide keeps two independent tunnel routes and two bridge crossings", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var rules = manifest.LoadUnits();
            const string path = "isometric/maps/tunnel-divide.mapsource.json";
            var map = GameMap.Load(manifest.Files.Read(path), rules);
            var set = StartingSet.Load(manifest.Files.Read(manifest.Settings.Match.DefaultStartSet));
            var assignments = new Dictionary<string, PlayerDefinition> { ["west"] = new(1, "West"), ["east"] = new(2, "East") };
            var match = map.Prepare(assignments, set);
            using var world = match.CreateWorld();
            NavigationChecks.Check(match.Bridges.Count == 2 && match.Bridges.All(bridge =>
                world.TryGetBridge(bridge.Actor, out bool open) && open), "An authored bridge is missing or closed.");
            var initial = new EntityPose[world.Count];
            world.CopyPoses(initial);
            var north = initial.Where(pose => pose.TransitEndpoint.Network == "north-ridge").OrderBy(pose => pose.Current.X).ToArray();
            var south = initial.Where(pose => pose.TransitEndpoint.Network == "south-ridge").OrderBy(pose => pose.Current.X).ToArray();
            NavigationChecks.Check(north.Length == 2 && south.Length == 2 &&
                world.TransitLinks(north[0].Id).Single().Endpoint == north[1].Id &&
                world.TransitLinks(south[0].Id).Single().Endpoint == south[1].Id, "A tunnel links to the wrong exit.");

            int tank = rules.Units.ToList().FindIndex(type => type.Id == "tank");
            var destination = new WorldPosition(68 * 1024 + 512, 22 * 1024 + 512);
            var actor = world.AddInitialUnit(tank, destination with { X = 19 * 1024 + 512 }, owner: 1);
            world.Step([new(1, 0, 1, CommandKind.Move, actor, destination)]);
            bool entered = false, exited = false;
            var poses = new EntityPose[world.Count];
            for (int tick = 0; tick < 800; tick++)
            {
                foreach (var e in world.Events)
                {
                    if (e.Entity != actor) continue;
                    entered |= e.Kind == WorldEventKind.TransitEntered && e.TargetEntity == north[0].Id;
                    exited |= e.Kind == WorldEventKind.TransitExited && e.TargetEntity == north[1].Id;
                }
                world.CopyPoses(poses);
                if (poses[^1].Current == destination) break;
                world.Step();
            }
            NavigationChecks.Check(entered && exited && poses[^1].Current == destination,
                "The tank did not take the north tunnel or lost its destination.");
        });

        test("Maps compiled: canonical palettes and slots ignore authoring layout but retain placement order", () =>
        {
            var catalog = units.Value;
            var source = fixture.Value;
            var compiled = MapCompiler.Compile(source, catalog);
            static MapLayer Reverse(MapLayer layer) => new(layer.Palette.Reverse().ToArray(), layer.Cells.Select(i => layer.Palette.Count - 1 - i).ToArray());
            var equivalent = MapCompiler.Compile(Copy(source, Reverse(source.Terrain), Reverse(source.Visual), source.Slots.Reverse().ToArray()), catalog);
            NavigationChecks.Check(compiled.Write() == equivalent.Write(), "Palette or slot list order changed canonical output.");
            var reordered = MapCompiler.Compile(Copy(source, objects: source.Objects.Reverse().ToArray()), catalog);
            NavigationChecks.Check(compiled.GameplayFingerprint != reordered.GameplayFingerprint, "Object order was erased from identity.");
            using var first = compiled.Map.Prepare(players).CreateWorld();
            using var second = reordered.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(first.Report().StateHash != second.Report().StateHash, "The test did not exercise spawn order.");
            NavigationChecks.Check(MapCompiler.Compile(MapSource.Read(new("formatted", JsonNode.Parse(source.Write())!.ToJsonString(new() { WriteIndented = true }))), catalog).Write() == compiled.Write(), "Formatting changed compilation.");
        });

        test("Maps compiled: visuals change integrity but not gameplay identity or simulation", () =>
        {
            var catalog = units.Value;
            var source = fixture.Value;
            var manifest = topdown.Value;
            var compiled = MapCompiler.Compile(source, catalog);
            var changed = MapCompiler.Compile(Copy(source, visual: new(source.Visual.Palette.Select(p => "art-" + p).ToArray(), source.Visual.Cells)), catalog);
            NavigationChecks.Check(compiled.GameplayFingerprint == changed.GameplayFingerprint && compiled.DataFingerprint != changed.DataFingerprint, "Visual and gameplay identity were mixed.");
            using var first = compiled.Map.Prepare(players).CreateWorld();
            using var second = changed.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(first.Report() == second.Report(), "Visual data changed the world.");
            var tampered = JsonNode.Parse(compiled.Write())!;
            tampered["map"]!["visual"]!["palette"]![0] = "different-art";
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("tampered", tampered.ToJsonString()), catalog));
            var changedCatalog = manifest.LoadUnits(manifest.Rules.Append(new ContentSource("extra-unit.yaml",
                "compilation-test-extra-unit: {Health: {HP: 1}}")));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("wrong-content", compiled.Write()), changedCatalog));
        });

        test("Maps compiled: invalid input, unsupported geometry, duplicate keys and damaged artifacts fail closed", () =>
        {
            var catalog = units.Value;
            var source = fixture.Value;
            var compiled = MapCompiler.Compile(source, catalog);
            foreach (var mutate in new Action<JsonNode>[]
            {
                n => n["geometry"] = "heightfield",
                n => n["version"] = 2,
                n => n["compilerVersion"] = 2,
                n => n["extra"] = true,
                n => n["map"]!["cellSize"] = 512,
                n => n["map"]!["size"]![0] = int.MaxValue,
                n => n["map"]!["terrain"]!["cells"]![0] = -1,
                n => n["map"]!["terrain"]!["palette"]![0] = "missing-terrain",
                n => n["map"]!["objects"]![0]!["type"] = "missing-type",
                n => n["map"]!["objects"]![0]!["owner"] = "missing-owner",
                n => n["map"]!["objects"]![1]!["id"] = n["map"]!["objects"]![0]!["id"]!.GetValue<string>(),
                n => n["map"]!["objects"]![0]!["position"] = new JsonArray(1, 2, 3),
                n => n["map"]!["objects"]![0]!["position"]![0] = 1.5,
                n => n["map"]!["id"] = new string('x', MapCompiler.MaximumTextBytes + 1),
                n => n["map"]!["slots"] = null,
                n => n["gameplayFingerprint"] = new string('0', 64)
            })
            {
                var node = JsonNode.Parse(compiled.Write())!; mutate(node);
                NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("invalid", node.ToJsonString()), catalog));
            }
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("duplicate", compiled.Write().Replace("\"version\":1", "\"version\":1,\"version\":1")), catalog));
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Read(new("trailing", compiled.Write() + " {}"), catalog));
            var raised = source.Objects.ToArray(); raised[0] = raised[0] with { Position = new(4608, 5632, 1) };
            NavigationChecks.Reject<ContentException>(() => MapCompiler.Compile(Copy(source, objects: raised), catalog));
        });

        test("Maps compiled: source ownership, late placement failure and cancellation preserve callers and files", () =>
        {
            var catalog = units.Value;
            var source = fixture.Value;
            var palette = source.Terrain.Palette.ToArray(); var cells = source.Terrain.Cells.ToArray();
            var layer = new MapLayer(palette, cells); palette[0] = "changed"; cells[0] = -1;
            var owned = MapCompiler.Compile(Copy(source, terrain: layer), catalog);
            NavigationChecks.Check(owned.GameplayFingerprint == MapCompiler.Compile(source, catalog).GameplayFingerprint, "Source retained mutable caller arrays.");
            var objects = source.Objects.ToArray(); objects[1] = objects[1] with { Position = objects[0].Position };
            var overlap = MapCompiler.Compile(Copy(source, objects: objects), catalog);
            NavigationChecks.Reject<ContentException>(() => overlap.Map.Prepare(players).CreateWorld());
            using var retry = owned.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(retry.Count == 3, "Rejected world leaked into the next initialization.");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            NavigationChecks.Reject<OperationCanceledException>(() => MapCompiler.Compile(source, catalog, cancelled.Token));
            string path = Path.Combine(Path.GetTempPath(), "openrts-map-" + Guid.NewGuid().ToString("N") + ".ortmap.json");
            try
            {
                MapCompiler.Save(owned, path); string before = File.ReadAllText(path);
                NavigationChecks.Reject<OperationCanceledException>(() => MapCompiler.Save(owned, path, cancelled.Token));
                NavigationChecks.Check(File.ReadAllText(path) == before && MapCompiler.Read(new(path, before), catalog).DataFingerprint == owned.DataFingerprint, "Cancelled save replaced the installed artifact.");
            }
            finally { File.Delete(path); }
            NavigationChecks.Check(!typeof(MapCompiler).Assembly.GetReferencedAssemblies().Any(a => a.Name!.Contains("Godot") || a.Name == "OpenWarfareRTS.Network"), "Map compiler acquired a host dependency.");
        });

        test("Maps compiled: tiny independent fixture and rejected start configuration remain separate contracts", () =>
        {
            var catalog = units.Value;
            var tiny = MapCompiler.Compile(MapSource.Read(Read("maps/compilation-fixture.mapsource.json")), catalog);
            using var world = tiny.Map.Prepare(players).CreateWorld();
            NavigationChecks.Check(world.Count == 2 && world.Width == 4096 && world.Depth == 3072, "Independent fixture was not usable.");
            var skirmish = MapCompiler.Compile(MapSource.FromM1(Read(TestContent.DefaultMap), catalog), catalog).Map;
            var invalid = StartingSet.Load(new("invalid-start.yaml", "version: 1\nid: invalid\ncredits: 0\nunits:\n  - {type: rifleman, offset: [536870912, 0]}\n"));
            NavigationChecks.Reject<ContentException>(() => skirmish.Prepare(players, invalid));
            using var valid = skirmish.Prepare(players, StartingSet.Load(Read(TestContent.DefaultStartSet))).CreateWorld();
            NavigationChecks.Check(valid.Count > 2, "A rejected configuration invalidated the reusable map.");
        });
    }
}

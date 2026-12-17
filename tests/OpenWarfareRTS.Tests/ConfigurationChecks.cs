using DeclarativeContent;
using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Samples;
using static NavigationChecks;

internal static class ConfigurationChecks
{
    private static void Check(bool value, string message) => NavigationChecks.Check(value, message);

    public static void Run(Action<string, Action> test)
    {
        test("Configuration: recursive directories have stable order, deduplicate paths and share inheritance", () =>
        {
            InDirectory((root, write) =>
            {
                write("rules/z/tank.yml", "tank: {Inherits: ^unit, Health: {HP: 200}}\n");
                write("rules/a.yaml", "^unit: {Health: {HP: 100}}\nscout: {Inherits: ^unit}\n");
                write("rules/notes.txt", "not yaml");
                write("game.yaml", "Version: 1\nTitle: Test\nRules: [rules, rules/./a.yaml]\n");
                var manifest = GameManifest.Load(ContentFiles.FromDirectory(root));
                Check(manifest.Rules.Select(source => source.Name).SequenceEqual(["rules/a.yaml", "rules/z/tank.yml"]), "Directory order or deduplication");
                var expected = UnitCatalog.Load([new("combined.yaml", "^unit: {Health: {HP: 100}}\nscout: {Inherits: ^unit}\ntank: {Inherits: ^unit, Health: {HP: 200}}\n")]);
                Check(manifest.LoadUnits().Summary == expected.Summary, "Moving definitions across directories changed gameplay");
                write("rules/z/duplicate.yaml", "scout: {Health: {HP: 1}}\n");
                ExpectContent(() => GameManifest.Load(Path.Combine(root, "game.yaml")).LoadUnits(), "rules/z/duplicate.yaml");
            });
        });
        test("Localization: first launch uses supported OS languages and respects stored choices", () =>
        {
            string[] languages = ["ru", "en"];
            foreach (string? system in new string?[] { null, "", "de", "C", "en" })
                Check(LocalizedText.SelectLanguage(null, system, languages) == "en", "Expected English for " + system);
            Check(LocalizedText.SelectLanguage("", "ru", languages) == "ru", "Russian system language ignored");
            Check(LocalizedText.SelectLanguage("en", "ru", languages) == "en" &&
                LocalizedText.SelectLanguage("ru", "en", languages) == "ru", "Saved choice lost");
            Check(LocalizedText.SelectLanguage("fr", "ru", languages) == "en", "Unsupported preference");
            Check(LocalizedText.SelectLanguage(null, "de", ["de", "en"]) == "de", "Available languages must come from the pack");
        });
        test("Localization: split files, format ordering, cultures and fallback", () =>
        {
            var text = new LocalizedText("en");
            text.AddLayer([new("menu.yaml", "title: Меню"), new("events.yaml", "alert: '{0} · {1:0.0}'")]);
            text.AddLayer([new("english/events.yaml", "alert: '{1:0.0} · {0}'")]);
            Check(text.Format("alert", "Name {0}", 2.5) == "2.5 · Name {0}", "Reordering, precision or recursive substitution");
            Check(text.Text("title") == "Меню" && text.Text("custom-name") == "custom-name", "Missing translation fallback");
            var ru = new LocalizedText("ru");
            ru.AddLayer([new("time.yaml", "seconds: '{0:0.0} с'")]);
            Check(ru.Format("seconds", 2.5) == "2,5 с", "The locale must control numeric formatting");
            foreach (string invalid in new[] { "alert: '{0}'", "alert: '{1} {2}'", "alert: '{0'", "x: a\nx: b" })
            {
                try { text.AddLayer([new("invalid.yaml", invalid)]); }
                catch (InvalidDataException e) when (e.Message.Contains("invalid.yaml")) { continue; }
                throw new InvalidOperationException("Bad localization accepted: " + invalid);
            }
            try { text.AddLayer([new("one.yaml", "same: a"), new("two.yaml", "same: b")]); }
            catch (InvalidDataException e) when (e.Message.Contains("one.yaml") && e.Message.Contains("two.yaml")) { return; }
            throw new InvalidOperationException("Duplicate localization key across files");
        });
        test("Localization: English fills missing entries across shared and game packs", () =>
        {
            var text = LocalizedText.Load("ru",
                locale => [new("settings.yaml", locale == "en" ? "title: Menu\nback: Back" : "title: Меню")],
                locale => locale == "en" ? [new("game.yaml", "title: Game\nalert: 'Lost {0}'")] : []);
            Check(text.Text("title") == "Меню" && text.Text("back") == "Back" &&
                text.Format("alert", 4) == "Lost 4", "English must only fill in missing translations");
        });
        test("Localization: shared and sandbox packs cover both languages", () =>
        {
            var common = ContentFiles.FromDirectory("src/OpenWarfareRTS.Godot/Localization");
            var game = ContentFiles.FromDirectory("sandbox/content/localization");
            LocalizedText Load(string language) => LocalizedText.Load(language,
                locale => common.Expand([locale]), locale => game.Expand([locale]));
            var catalog = Load("en");
            Check(Load("ru").Text("Долина") == "Долина", "Russian content names need explicit translations");
            var keys = new HashSet<string>();
            foreach (string root in new[] { "src/OpenWarfareRTS.Godot/Localization", "sandbox/content/localization" })
            {
                var files = ContentFiles.FromDirectory(root);
                var ru = files.Expand(["ru"]);
                var en = files.Expand(["en"]);
                static IEnumerable<string> Keys(ContentSource file) => LocalizedText.ReadMap<string>(file).Keys;
                Check(!ru.SelectMany(Keys).Except(en.SelectMany(Keys)).Any(), "Missing English strings in " + root);
                keys.UnionWith(en.SelectMany(Keys));
            }
            Check(catalog.Text("Долина") == "Valley" && catalog.Text("events.unit-lost") == "Unit lost", "Untranslated content");
            Check(keys.Contains("settings.language"), "Missing language choice");
            var voices = LocalizedText.ReadMap<Announcer>(ContentFiles.FromDirectory("sandbox/content").Read("audio/announcers.yaml"));
            Check(voices["ru"].Clips["Attack"] != voices["en"].Clips["Attack"], "Voice paths must be independent");
        });
        test("Configuration: match alert intervals have bounded presentation defaults", () =>
        {
            Check(GameSettings.Load([]).Presentation is { EventIntervalSeconds: 8, SoundIntervalSeconds: 4 }, "Alert defaults");
            var custom = GameSettings.Load([new("alerts.yaml", "Presentation: {EventIntervalSeconds: 12, SoundIntervalSeconds: 0}")]);
            Check(custom.Presentation is { EventIntervalSeconds: 12, SoundIntervalSeconds: 0 }, "Alert overrides or mute");
            foreach (var invalid in new[] { "EventIntervalSeconds: 0", "SoundIntervalSeconds: -1", "EventIntervalSeconds: 61", "SoundIntervalSeconds: 61" })
                ExpectContent(() => GameSettings.Load([new("alerts.yaml", $"Presentation: {{{invalid}}}")]), "alerts.yaml:");
        });
        test("Configuration: virtual filesystem enumeration order does not affect expansion", () =>
        {
            var files = new ContentFiles(path => path, path => path switch
            {
                "rules" => ["rules/z.yaml", "rules/nested", "rules/a.yml", "rules/image.png"],
                "rules/nested" => ["rules/nested/b.yaml"],
                _ => null
            });
            Check(files.Expand(["rules", "rules/a.yml"]).Select(source => source.Name)
                .SequenceEqual(["rules/a.yml", "rules/nested/b.yaml", "rules/z.yaml"]), "Virtual filesystem order leaked");
        });
        test("Configuration: manifest errors keep source context", () =>
        {
            InDirectory((root, write) =>
            {
                write("unit.yaml", "unit: {Health: {HP: 1}}\n");
                Directory.CreateDirectory(Path.Combine(root, "empty"));
                foreach (string text in new[]
                {
                    "Version: 2\nTitle: Test\nRules: [unit.yaml]",
                    "Version: 1\nTitle: Test\nRulse: [unit.yaml]",
                    "Version: 1\nTitle: Test\nRules: unit.yaml",
                    "Version: 1\nTitle: Test\nRules: []",
                    "Version: 1\nTitle: Test\nRules: [missing.yaml]",
                    "Version: 1\nTitle: Test\nRules: [empty]",
                    "Version: 1\nTitle: Test\nRules: [../outside.yaml]",
                    "Version: 1\nTitle: Test\nRules: &files [unit.yaml]"
                })
                {
                    write("game.yaml", text);
                    ExpectContent(() => GameManifest.Load(Path.Combine(root, "game.yaml")), "game.yaml:");
                }
            });
        });
        test("Configuration: shared YAML armor validates unit and weapon references, including templates", () =>
        {
            InDirectory((root, write) =>
            {
                write("game.yaml", "Version: 1\nTitle: Test\nRules: [units.yaml]\nArmor: [armor.yaml, extra.yaml]\nWeapons: [weapons.yaml]");
                write("armor.yaml", "Types: [Ceramic]\nDefault: Reinforced");
                write("extra.yaml", "Types: [Reinforced]");
                write("units.yaml", "u: {Health: {HP: 1}}\nv: {Health: {HP: 1, Armor: Ceramic}}");
                write("weapons.yaml", "rifle: {Weapon: {Versus: {Ceramic: 0}}}");
                UnitCatalog Load() => GameManifest.Load(Path.Combine(root, "game.yaml")).LoadUnits();
                Check(Load().Units.Select(u => u.Armor).SequenceEqual(["Reinforced", "Ceramic"]), "Manifest did not bind armor from YAML.");

                write("units.yaml", "^unused: {Health: {Armor: Missing}}\nu: {Health: {HP: 1}}");
                ExpectContent(() => Load(), "[^unused.Health.Armor]: Unknown armor type 'Missing'");
                write("units.yaml", "u: {Health: {HP: 1, Armor: ceramic}}");
                ExpectContent(() => Load(), "[u.Health.Armor]: Unknown armor type 'ceramic'");
                write("units.yaml", "u: {Health: {HP: 1}}");
                write("weapons.yaml", "^unused: {Weapon: {Versus: {Missing: 0}}}\nrifle: {Weapon: {}}");
                ExpectContent(() => Load(), "[^unused.Weapon.Versus.Missing]: Unknown armor type 'Missing'");
                write("weapons.yaml", "rifle: {Weapon: {Versus: {Missing: 100}}}");
                ExpectContent(() => Load(), "[rifle.Weapon.Versus.Missing]: Unknown armor type 'Missing'");
                write("extra.yaml", "Types: [Ceramic]");
                ExpectContent(() => Load(), "Duplicate armor type 'Ceramic'");
                write("extra.yaml", "Types: [Other]");
                ExpectContent(() => Load(), "[Default]: Unknown armor type 'Reinforced'");
            });
        });
        test("Configuration: optional faction colors belong to the lobby", () =>
        {
            var lobby = GameSettings.Load([new("settings.yaml", """
                Lobby:
                  DefaultFaction: a
                  Factions:
                    - {Id: a, Name: A, DefaultColor: navy}
                    - {Id: b, Name: B}
                """)]).Lobby;
            Check(lobby.Factions[0].DefaultColor == "navy" && lobby.Factions[1].DefaultColor is null,
                "Faction palette preference lost");
        });
        test("Configuration: settings reject invalid fields, ranges and menu defaults", () =>
        {
            foreach (string text in new[]
            {
                "Lobby: {InputDelay: 0}",
                "Lobby: {DefaultFaction: unknown}",
                "Lobby: {DefaultFaction: a, Factions: [{Id: a, Name: A}, {Id: a, Name: B}]}",
                "Lobby: {DefaultFaction: a, Factions: [{Id: a}]}",
                "Simulation: {TickRate: 0}", "Simulation: {SpeedPerTick: 1025}",
                "Simulation: {Tickrate: 25}", "Unknown: {}", "Match: {DefaultMap: ../outside.yaml}",
                "SensorRanges: {Radar: {Owners: [Enemy]}}",
                "SensorRanges: {Radar: {Mode: Sometimes}}",
                "SensorRanges: {Radar: {Color: invalid}}",
                "SensorRanges: {Radar: {Color: ''}}",
                "SensorRanges: {Radar: {Owner: Own}}",
                "Presentation: {Renderer: Canvas2D}",
                "Presentation: {Camera: Invalid}",
                "Match: {Maps: [{Path: a.yaml}]}",
                "Match: {Maps: [{Path: a.yaml, Title: A}]}",
                "Match: {DefaultMap: a.yaml, Maps: [{Path: a.yaml, Title: A}, {Path: a.yaml, Title: B}]}"
            }) ExpectContent(() => GameSettings.Load([new("settings.yaml", text)]), "settings.yaml:");
        });
        test("Configuration: water draft is inherited visual metadata", () =>
        {
            UnitCatalog Read(string draft) => UnitCatalog.Load([new("draft.yaml",
                $"^boat: {{Health: {{HP: 100}}, Presentation: {{Model: boat{draft}}}}}\nboat: {{Inherits: ^boat}}")]);
            var dry = Read("");
            var wet = Read(", WaterDraft: 0.23");
            Check(dry.Presentations[0].WaterDraft == 0 && wet.Presentations[0].WaterDraft == .23 &&
                dry.Summary == wet.Summary, "Visual draft must not affect gameplay.");
            ExpectContent(() => Read(", WaterDraft: -0.1"), "draft.yaml:");
        });
        test("Configuration: sensor range YAML controls defaults and owner policy", () =>
        {
            var settings = GameSettings.Load([new("ranges.yaml", """
                SensorRanges:
                  Jam: {Mode: Always, Color: "#ff000080", Owners: [Own, Neutral]}
                  Radar: {Mode: Hidden, Owners: []}
                  Types:
                    custom: {Label: Рабочая зона, Mode: Always, Color: "#1100ff80"}
                """)]).SensorRanges;
            Check(settings.Jam.Mode == SensorRangeMode.Always && settings.Jam.Color == "#ff000080" &&
                settings.Jam.Owners.SequenceEqual([SensorRangeOwner.Own, SensorRangeOwner.Neutral]), "Custom range defaults lost");
            Check(settings.Radar.Owners.Length == 0 && settings.Radar.Mode == SensorRangeMode.Hidden,
                "Explicitly empty policy must prohibit all owners");
            Check(settings.Stealth.Mode == SensorRangeMode.Selected &&
                settings.Stealth.Owners.SequenceEqual([SensorRangeOwner.Own, SensorRangeOwner.Allies]), "Safe defaults changed");
            Check(settings.Types["custom"] is { Label: "Рабочая зона", Mode: SensorRangeMode.Always, Color: "#1100ff80" },
                "A general-purpose range type was lost");
            var basic = UnitCatalog.Load([new("unit.yaml", "unit: {Health: {HP: 100}, Presentation: {Model: actor}}")]);
            var visual = UnitCatalog.Load([new("unit.yaml", """
                unit:
                  Health: {HP: 100}
                  Presentation:
                    Model: actor
                    SelectionPriority: 90
                    SelectionType: apc
                    Ranges: [{Type: custom, Source: Attack, Radius: 5120, Color: "#00ff0080"}]
                """)]);
            Check(basic.Summary == visual.Summary && visual.Presentations[0] is { SelectionPriority: 90, SelectionType: "apc" } &&
                visual.Presentations[0].Ranges!.Single() is { Type: "custom", Source: RangeOverlaySource.Attack, Radius: 5120 },
                "Selection and circle metadata must load independently of gameplay fingerprints");
            var manifest = LiveContent.Manifest("topdown/game.yaml");
            Check(manifest.Settings.SensorRanges.Jam.Color == "#ffb840a6" &&
                manifest.Settings.SensorRanges.Radar.Mode == SensorRangeMode.Selected, "Sandbox YAML defaults not loaded");
        });
        test("Configuration: sandbox manifest loads live catalogs and feeds map world settings", () =>
        {
            var manifest = LiveContent.Manifest("topdown/game.yaml");
            var catalog = manifest.LoadUnits();
            var files = manifest.Files;
            manifest.LoadModels().ValidateUnits(catalog);
            var effects = EffectCatalog.Load(manifest.Effects);
            Check(catalog.Units.SelectMany(unit => unit.Weapons).All(mount => effects.Weapons.ContainsKey(mount.Weapon.Id)),
                "A live weapon has no effect definition");
            var match = MapScenario.Load(catalog, files.Read, manifest.Settings.Match.DefaultMap,
                defaultStartSetPath: manifest.Settings.Match.DefaultStartSet);
            var settings = GameSettings.Load([new("custom.yaml", "Simulation: {TickRate: 40, SpeedPerTick: 64}")]).Simulation;
            using var world = match.CreateWorld(new(), speedPerTick: settings.SpeedPerTick, tickRate: settings.TickRate);
            using var original = match.CreateWorld();
            Check(world.TickRate == 40 && world.SpeedPerTick == 64 && original.TickRate == 25 && original.SpeedPerTick == 128, "Settings did not reach world");
            Check(world.Report().StateHash != original.Report().StateHash, "World settings are absent from state hash");
            var fixedMatch = MapScenario.Load(catalog, files.Read, "test/maps/fixture.yaml", defaultStartSetPath: "unused.yaml");
            Check(fixedMatch.UnitCount > 0, "Default starting set was forced on a fixed map");
        });
        test("Configuration: isometric mod loads its models directly by unit model ID", () =>
        {
            var standard = LiveContent.Manifest("topdown/game.yaml");
            var isometric = LiveContent.Manifest("isometric/game.yaml");
            Check(standard.Settings.Presentation is { Renderer: GameRenderer.Godot3D, Camera: GameCamera.Default } &&
                isometric.Settings.Presentation is { Renderer: GameRenderer.Godot3D, Camera: GameCamera.Isometric }, "Presentation profile was ignored");
            var units = isometric.LoadUnits();
            var models = isometric.LoadModels();
            models.ValidateUnits(units);
            Check(isometric.Settings.Presentation.ModelOverrides.Count == 0, "Isometric models must load without overrides.");
            Check(models.Models.Keys.All(id => !id.StartsWith("iso-", StringComparison.Ordinal)),
                "Isometric model IDs must use their local names.");
            foreach (var (id, resource) in new[]
            {
                ("tank", "medium-tank-hull.tres"), ("attack-aircraft", "attack-aircraft.tres"), ("awacs", "awacs.tres"),
                ("barracks", "barracks.tres"), ("civilian-house", "civilian-house-normal.tres"),
                ("civilian-apartments", "civilian-apartments-normal.tres")
            })
                Check(models.Models[id].Parts.Any(part => part.Resource.EndsWith("/isometric/" + resource, StringComparison.Ordinal)) &&
                    !models.Models.ContainsKey("iso-" + id), $"Isometric artwork must be declared directly for model '{id}'.");
            foreach (string variant in new[] { "cannon", "mixed" })
            {
                var parts = models.Models["bunker-" + variant].Parts;
                Check(parts.Any(p => p.Resource.EndsWith("/isometric/bunker.tres", StringComparison.Ordinal)) &&
                    parts.Any(p => p.Resource.EndsWith($"/isometric/bunker-{variant}-turret.tres", StringComparison.Ordinal) &&
                        p.Facing == ModelFacing.Weapon && p.Facings == 16 && p.VisibleWhen is { Count: 0 }),
                    $"The fixed {variant} bunker must display its isometric hull and rotating turret immediately.");
            }
            const string tankIcon = "res://assets/icons/isometric-game/iso-tank.png";
            Check(models.Models["tank"].Icon == tankIcon,
                "The generated isometric tank icon was not attached to its model ID.");
            Check(models.Models["headquarters"].Icon == "res://assets/icons/isometric-game/iso-radar.png" &&
                models.Models["crane"].Icon == "res://assets/icons/isometric-game/iso-crane.png" &&
                !models.Models.ContainsKey("iso-radar") && !models.Models.ContainsKey("iso-crane"),
                "The generated building icons were not attached");
            var yard = units.Units.Single(unit => unit.Id == "naval-shipyard");
            foreach (var id in yard.Products.Select(product => product.Unit).Append(yard.Id))
            {
                var model = units.Presentations.Single(binding => binding.UnitId == id).Model!;
                Check(models.Models[model].Icon == $"res://assets/icons/naval/{model}.png",
                    $"The naval construction menu must use the composed isometric icon for '{id}'.");
            }
            var standardModels = standard.LoadModels().Models;
            Check(standardModels["tank"].Icon is null, "Composed icons leaked into the standard profile");
            Check(ReferenceEquals(standardModels["supply-tiltrotor"].Parts, standardModels["supply-carryall"].Parts),
                "The top-down supply tiltrotor did not load its model override.");
        });
        test("Configuration: mods declare installed modes, the default and isolation", () =>
        {
            var files = LiveContent.Files;
            var mods = ModCatalog.Load(files);
            Check(mods.Default == "isometric" && mods.Mods.Select(mod => mod.Id).SequenceEqual(["isometric", "topdown"]),
                "Installed modes or the default changed");
            Check(mods.Require("isometric").Manifest == "isometric/game.yaml" &&
                mods.Require("topdown").Manifest == "topdown/game.yaml", "A mod manifest path changed");
            foreach (var mod in mods.Mods)
            {
                var manifest = GameManifest.Load(files, mod.Manifest);
                var sources = manifest.Rules.Concat(manifest.Terrain).Concat(manifest.Weapons).Concat(manifest.Models)
                    .Concat(manifest.Icons).Concat(manifest.Effects).Select(source => source.Name)
                    .Append(manifest.ReadTerrainArtwork()!.Name);
                bool Owns(string path) => path.StartsWith(mod.Id + "/", StringComparison.Ordinal);
                Check(sources.All(Owns), $"Mod '{mod.Id}' reads definitions outside its catalog: " + string.Join(", ", sources));
                var match = manifest.Settings.Match;
                Check(match.StartingSets.Select(choice => choice.Path).Append(match.DefaultStartSet).Append(match.AiConfig).All(Owns),
                    $"Mod '{mod.Id}' reads a starting set or AI profile outside its catalog.");
                Check(match.Maps.Select(choice => choice.Path).Append(match.DefaultMap).All(path => Owns(path) ||
                    mod.Id == "topdown" && path.StartsWith("labs/maps/", StringComparison.Ordinal)),
                    $"Mod '{mod.Id}' reads another mode's maps.");
                foreach (var choice in match.Maps)
                    files.Read(choice.Path);
            }
            Check(GameManifest.Load(files, mods.Require("isometric").Manifest).Settings.Presentation.Camera == GameCamera.Isometric,
                "The isometric mode lost its camera");
            Check(GameManifest.Load(files, mods.Require("topdown").Manifest).Settings.Presentation.Camera == GameCamera.Default,
                "The topdown mode gained another camera");
            Check(GameContent.ResolveManifest(files, null) == "isometric/game.yaml", "The launch default is not the default mod");
            Check(GameContent.ResolveManifest(files, "topdown") == "topdown/game.yaml", "A mod ID did not resolve");
            Check(GameContent.LoadManifest("sandbox/content", "topdown").Settings.Presentation.Camera == GameCamera.Default,
                "The filesystem host did not resolve a mod ID");
        });
        test("Configuration: the isometric showcases place every actor with its declared model scale", () =>
        {
            var manifest = LiveContent.Manifest("isometric/game.yaml");
            var catalog = manifest.LoadUnits();
            var models = manifest.LoadModels();
            var expected = catalog.Presentations.Where(binding => binding.Model is not null && binding.UnitId != "road-bridge")
                .Select(binding => binding.UnitId).Order(StringComparer.Ordinal);
            using var world = AssetShowcaseScenario.Create(catalog);
            var poses = new EntityPose[world.Count];
            world.CopyPoses(poses);
            using var naval = NavalScenario.Load(catalog, LiveContent.Read(NavalScenario.MapPath)).CreateWorld();
            var lakePoses = new EntityPose[naval.Count];
            naval.CopyPoses(lakePoses);
            var showcase = poses.Concat(lakePoses.Where(pose => pose.Presentation.Owner == 1)).ToArray();
            var displayed = showcase.Select(pose => catalog.Units[pose.UnitType].Id).Order(StringComparer.Ordinal);
            Check(displayed.SequenceEqual(expected), "The general and naval showcases must cover each actor once, outside the bridge scenario.");
            foreach (var pose in showcase)
            {
                var type = catalog.Units[pose.UnitType];
                var model = models.Models[catalog.Presentations[pose.UnitType].Model!];
                Check(!type.Movable || model.Scale < 1, $"The isometric model for {type.Id} needs a reduced Scale.");
                Check(type.Flight is null || pose.Flight.Airborne, $"The Showcase aircraft {type.Id} is on the ground.");
            }
        });
        test("Configuration: test snapshot is self-contained and independent of live content", () =>
        {
            foreach (string mode in new[] { "topdown", "isometric" })
            {
                var manifest = TestContent.Manifest(mode + "/game.yaml");
                var sources = manifest.Rules.Concat(manifest.Terrain).Concat(manifest.Weapons).Concat(manifest.Models)
                    .Concat(manifest.Effects).Select(source => source.Name);
                Check(sources.All(name => name.StartsWith("test/", StringComparison.Ordinal)),
                    $"Test mode {mode} still reads live content: " + string.Join(", ", sources));
                Check(manifest.LoadUnits().Summary.DefinitionCount > 0, "Test catalog is empty: " + mode);
            }
            var topdown = TestContent.Manifest("topdown/game.yaml");
            var units = topdown.LoadUnits();
            topdown.LoadModels().ValidateUnits(units);
            var match = MapScenario.Load(units, TestContent.Read, topdown.Settings.Match.DefaultMap,
                defaultStartSetPath: topdown.Settings.Match.DefaultStartSet);
            using var world = match.CreateWorld();
            Check(world.Count == 14, "Test map or start set changed");
            Check(!ModCatalog.Load(LiveContent.Files).Mods.Any(mod => mod.Id == "test"),
                "The test snapshot must not appear as a playable mod");
        });
        test("Configuration: mods reject malformed declarations and missing manifests", () =>
        {
            InDirectory((root, write) =>
            {
                write("rules/unit.yaml", "unit: {Health: {HP: 1}}\n");
                foreach (var text in new[]
                {
                    "Version: 1\nTitle: T\nDefault: missing\nMods: {a: {Title: A, Manifest: rules/unit.yaml}}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {a: {Title: A, Manifest: rules/missing.yaml}}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {a: {Title: A, Manifest: ../outside.yaml}}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {a: {Title: A, Manifest: rules/unit.json}}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {a: {Title: A, Manifest: rules/unit.yaml, Unknown: 1}}\n",
                    "Version: 1\nTitle: T\nDefault: a\nMods: {bad/id: {Title: A, Manifest: rules/unit.yaml}}\n"
                })
                {
                    write("mods.yaml", text);
                    ExpectContent(() => ModCatalog.Load(ContentFiles.FromDirectory(root)), "mods.yaml");
                }
            });
        });
        test("Configuration: icon declarations require concrete models and res paths", () =>
        {
            InDirectory((root, write) =>
            {
                write("rules/unit.yaml", "unit: {Health: {HP: 1}}\n");
                write("models/model.yaml", """
                    m:
                      Model:
                        Parts:
                          body: {Resource: 'res://body.tres'}
                        Animations:
                          idle: {Sequence: stand, Parts: [body]}
                    """);
                write("game.yaml", "Version: 1\nTitle: Test\nRules: [rules/unit.yaml]\nModels: [models/model.yaml]\nIcons: [icons.yaml]\n");
                write("icons.yaml", "m: res://m.png\n");
                var manifest = GameManifest.Load(Path.Combine(root, "game.yaml"));
                Check(manifest.LoadModels().Models["m"].Icon == "res://m.png", "Icon declaration was not applied");
                foreach (var (text, context) in new[]
                {
                    ("unknown: res://unknown.png\n", "unknown"),
                    ("m: m.png\n", "res://"),
                    ("^m: res://m.png\n", "concrete"),
                    ("m: ''\n", "icons.yaml:")
                })
                {
                    write("icons.yaml", text);
                    try
                    {
                        GameManifest.Load(Path.Combine(root, "game.yaml")).LoadModels();
                        throw new Exception("Expected an invalid icon declaration error: " + context);
                    }
                    catch (ContentException error)
                    {
                        Check(error.Message.Contains(context, StringComparison.Ordinal), "Missing icon diagnostic context: " + error.Message);
                    }
                }
            });
        });
    }

    private static void ExpectContent(Action action, string context)
    {
        try { action(); }
        catch (ContentException error)
        {
            Check(error.Message.Contains(context, StringComparison.Ordinal), "Missing diagnostic context: " + error.Message);
            return;
        }
        throw new Exception("Expected ContentException: " + context);
    }

    private static void InDirectory(Action<string, Action<string, string>> action)
    {
        string root = Path.Combine(Path.GetTempPath(), "openrts-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root, (path, text) =>
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            });
        }
        finally { Directory.Delete(root, true); }
    }
}

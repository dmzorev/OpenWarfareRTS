using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;
using OpenWarfareRTS.Core.Orders;
using OpenWarfareRTS.Core.Visibility;

internal sealed class TerrainScenario(UnitCatalog catalog)
{
	public const int Width = 48;
	public const int Depth = 32;
	public const int CellSize = WorldPosition.UnitsPerCell;
	public const int RampStartX = 7;
	public const int RampStartY = 10;
	public const int PlateauStartX = 15;
	public const int PlateauStartY = 4;
	public const int ReliefEndX = 23;
	public const int ReliefEndY = 14;
	public const int RampRise = CellSize / 4;
	public const int PlateauElevation = (PlateauStartX - RampStartX) * RampRise;
	public const int PondX = 44, PondY = 4, PondWidth = 4, PondDepth = 3;
	private const int VehicleSlopeLimit = 5 * CellSize / 16;
	private const int InfantrySlopeLimit = CellSize / 2;
	private static readonly (string Type, float X, float Y)[] Starts =
	[
		("scout", 5, 7.5f), ("scout", 5, 10), ("scout", 3, 8.5f),
		("tank", 7.5f, 6), ("terrain-apc", 8.5f, 8.0f), ("engineer", 6, 12), ("rifleman", 7.5f, 2.75f),
		("power-armor", 9, 2.75f),
		("uav-operator", 4, 5), ("sniper", 3.5f, 11.5f), ("rocketeer", 2.75f, 5.25f)
	];

	public static int UnitCount => Starts.Length + 1;
	public NavigationGrid Grid { get; } = CreateGrid(catalog.Locomotion!);
	private NavigationGrid? _ridgeGrid;
	public NavigationGrid RidgeGrid => _ridgeGrid ??= CreateGrid(catalog.Locomotion!, ridgePond: true);
	public WorldPosition RidgeTarget => Point(29.5f, 9.5f);
	public WorldPosition RidgeOverlook => Point(32.5f, 13.25f);
	public WorldPosition RidgePondCenter => Point(PondX + PondWidth / 2f, PondY + PondDepth / 2f);

	private WorldPosition Point(float x, float y)
	{
		var point = new WorldPosition((int)(x * CellSize), (int)(y * CellSize));
		return point with { Elevation = Grid.SurfaceElevationAt(point) };
	}

	public SimulationWorld CreateRidgeWorld()
	{
		var world = SimulationWorld.CreateWithMechanics(new GameplayMechanics
		{
			FogMode = FogMode.Explored, FogCellSize = CellSize, TerrainOccludesVision = true
		}, catalog.Units, Width * CellSize, Depth * CellSize, initialCapacity: 4, navigationGrid: RidgeGrid,
			players: [new PlayerDefinition(1, "Sandbox"), new PlayerDefinition(2, "Target")]);
		try
		{
			Add("ridge-cannon", Point(45.5f, 8.5f));
			Add("ridge-howitzer", Point(45.5f, 10.5f));
			Add("scout", Point(44.5f, 13.25f));
			Add("target-tank", RidgeTarget, 2);
			world.SynchronizeVisibility();
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, WorldPosition point, uint owner = 1) =>
			world.AddInitialUnit(Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id), point, owner);
	}

	private static NavigationGrid CreateGrid(LocomotionCatalog locomotion, bool ridgePond = false)
	{
		var samples = new SurfaceSample[Width * Depth];
		var rises = new SurfaceRise[samples.Length];
		// Adjacent planes share their edge heights because each axis uses the same profile at every crossing.
		ReadOnlySpan<int> hill = [0, 1, 3, 5, 7, 9, 11, 13, 15, 17, 18, 18, 17, 15, 13, 11, 9, 7, 5, 3, 1, 0];
		ReadOnlySpan<int> valley = [0, -1, -2, -4, -6, -8, -10, -12, -12, -12, -10, -8, -6, -4, -2, 0];
		for (int y = 0; y < Depth; y++)
			for (int x = 0; x < Width; x++)
			{
				int west = HeightAt(hill, x - 24), east = HeightAt(hill, x + 1 - 24);
				int north = NorthSouthHeight(valley, y), south = NorthSouthHeight(valley, y + 1);
				int riseX = east - west, riseY = south - north;
				int cell = y * Width + x;
				samples[cell] = new((west + east + north + south) / 2);
				rises[cell] = new(riseX, riseY);
			}
		for (int y = PlateauStartY; y < ReliefEndY; y++)
			for (int x = RampStartX; x < ReliefEndX; x++)
			{
				int cell = y * Width + x;
				if (x >= PlateauStartX) samples[cell] = new(PlateauElevation);
				else if (y >= RampStartY)
				{
					samples[cell] = new((x - RampStartX) * RampRise + RampRise / 2, Slope: RampRise);
					rises[cell] = new(RampRise, 0);
				}
			}
		var cliffs = new List<GridCell>();
		for (int x = PlateauStartX; x < ReliefEndX; x++)
			AddCliff(x, PlateauStartY - 1, PlateauElevation);
		for (int y = PlateauStartY; y < ReliefEndY; y++)
		{
			if (y < RampStartY) AddCliff(PlateauStartX - 1, y, PlateauElevation);
			AddCliff(ReliefEndX, y, PlateauElevation);
		}
		for (int x = RampStartX; x < ReliefEndX; x++)
		{
			if (x < PlateauStartX) AddCliff(x, RampStartY - 1, (x - RampStartX + 1) * RampRise);
			AddCliff(x, ReliefEndY, Math.Min(x - RampStartX + 1, PlateauStartX - RampStartX) * RampRise);
		}
		var terrain = new byte[samples.Length];
		byte steep = locomotion.TerrainIndex("steep-slope");
		byte verySteep = locomotion.TerrainIndex("very-steep-slope");
		for (int cell = 0; cell < rises.Length; cell++)
		{
			var rise = rises[cell];
			long gradientSquared = (long)rise.X * rise.X + (long)rise.Y * rise.Y;
			if (gradientSquared > InfantrySlopeLimit * InfantrySlopeLimit) terrain[cell] = verySteep;
			else if (gradientSquared > VehicleSlopeLimit * VehicleSlopeLimit) terrain[cell] = steep;
		}
		if (ridgePond)
		{
			byte water = locomotion.TerrainIndex("water");
			for (int y = PondY; y < PondY + PondDepth; y++)
				terrain.AsSpan(y * Width + PondX, PondWidth).Fill(water);
		}
		return new NavigationGrid(Width, Depth, terrain: terrain, surface: samples, rises: rises, cliffs: cliffs);

		static int HeightAt(ReadOnlySpan<int> profile, int point) =>
			(uint)point < profile.Length ? profile[point] * (CellSize / 8) : 0;

		static int NorthSouthHeight(ReadOnlySpan<int> valley, int y) =>
			HeightAt(valley, y - 16) - Math.Max(0, 4 - y) * RampRise;

		void AddCliff(int x, int y, int crest)
		{
			cliffs.Add(new(x, y));
			int cell = y * Width + x;
			samples[cell] = new(crest);
			rises[cell] = default;
		}
	}

	public SimulationWorld CreateWorld()
	{
		var world = new SimulationWorld(catalog.Units, Width * CellSize, Depth * CellSize,
			initialCapacity: UnitCount, navigationGrid: Grid,
			players: [new PlayerDefinition(1, "Sandbox"), new PlayerDefinition(2, "Target")]);
		try
		{
			var types = catalog.Units.Select((unit, index) => (unit.Id, Index: index)).ToDictionary(x => x.Id, x => x.Index);
			foreach (var (type, x, y) in Starts)
				world.AddInitialUnit(types[type], new WorldPosition((int)(x * CellSize), (int)(y * CellSize)), owner: 1);
			world.AddInitialUnit(types["target-tank"], new WorldPosition(11 * CellSize, 4 * CellSize), owner: 2);
			return world;
		}
		catch { world.Dispose(); throw; }
	}

	public SimulationWorld CreateDamageWorld()
	{
		var world = new SimulationWorld(catalog.Units, Width * CellSize, Depth * CellSize,
			initialCapacity: 6, navigationGrid: Grid, players: [new PlayerDefinition(1, "Sandbox"), new PlayerDefinition(2, "Targets")]);
		try
		{
			Add("tank", 3, 7, 1);
			Add("apc", 5, 9.5f, 1);
			Add("radar-buggy", 4, 3.5f, 1);
			Add("tank-mixed", 6, 6.5f, 1);
			Add("target-tank", 11, 7, 2);
			Add("tiltrotor", 9, 4, 2, 3200);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, float x, float y, uint owner, int altitude = 0)
		{
			var point = Point(x, y);
			world.AddInitialUnit(Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id),
				point with { Elevation = point.Elevation + altitude }, owner);
		}
	}

	public WorldCommand[] DamagePatrol => Enumerable.Range(0, 40).Select(i =>
		new WorldCommand(1 + i * 27, 0, i + 1, CommandKind.Move, new(6), Point(i % 2 == 0 ? 11.5f : 8.5f, 4))).ToArray();

	public SimulationWorld CreateWreckWorld(NavigationGrid grid)
	{
		var world = new SimulationWorld(catalog.Units, grid.Width * CellSize, grid.Height * CellSize, initialCapacity: 5,
			navigationGrid: grid, players: [new PlayerDefinition(1, "Sandbox"), new PlayerDefinition(2, "Targets")]);
		try
		{
			Add("fighter", 19, 20, 2, 3700);
			Add("escort-corvette", 12, 14, 2);
			Add("amphibious-apc", 17, 12, 2);
			Add("amphibious-apc", 23, 8, 2);
			Add("tank-mixed", 16, 8, 1);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int x, int y, uint owner, int altitude = 0) =>
			world.AddInitialUnit(Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id),
				new(x * CellSize, y * CellSize, altitude), owner);
	}

	public static WorldCommand[] WreckCommands =>
	[
		new(1, 0, 1, CommandKind.Move, new(1), new(19 * CellSize, 3 * CellSize)),
		new(1, 0, 2, CommandKind.Move, new(2), new(12 * CellSize, 11 * CellSize)),
		new(50, 0, 3, CommandKind.Destroy, new(1)),
		new(88, 0, 4, CommandKind.Destroy, new(2)),
		new(111, 0, 5, CommandKind.Destroy, new(3)),
		new(134, 0, 6, CommandKind.Destroy, new(4))
	];

	public NavigationGrid DestructionGrid { get; } = new(25, 18);

	public SimulationWorld CreateDestructionWorld()
	{
		var world = new SimulationWorld(catalog.Units, DestructionGrid.Width * CellSize, DestructionGrid.Height * CellSize,
			initialCapacity: 9, navigationGrid: DestructionGrid,
			players: [new PlayerDefinition(1, "Shooter"), new PlayerDefinition(2, "Targets")]);
		try
		{
			Add("target-tank", 10.5f, 6, 2, health: 23);
			Add("target-tank", 14.5f, 6, 2);
			Add("tiltrotor", 18, 7.5f, 2, elevation: 3200);
			// Preserve the gap from the smaller hull edge to the splash sample at y = 13.2.
			Add("target-tank", 8, 12.4f, 2, health: 50);
			Add("rifleman", 7.5f, 6, 1);
			Add("destruction-lab-tank", 14.5f, 10.6f, 1);
			Add("destruction-lab-rocketeer", 20, 10.5f, 1);
			Add("ridge-howitzer", 4, 13.2f, 1);
			Add("apc", 17.5f, 11.6f, 2);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, float x, float y, uint owner, int elevation = 0, int? health = null)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			var position = new WorldPosition((int)(x * CellSize), (int)(y * CellSize), elevation);
			world.AddInitialMapUnit(type, position, owner, isStart: false, initialHealth: health);
		}
	}

	public static WorldCommand[] DestructionCommands =>
	[
		new(32, 0, 1, CommandKind.AttackTarget, new(5), TargetEntity: new(1)),
		new(63, 0, 2, CommandKind.AttackTarget, new(6), TargetEntity: new(2)),
		new(94, 0, 3, CommandKind.Move, new(3), new(20 * CellSize, 7 * CellSize)),
		new(105, 0, 4, CommandKind.AttackTarget, new(7), TargetEntity: new(3)),
		new(148, 0, 5, CommandKind.ForceFire, new(8), Position: new(8 * CellSize, 13 * CellSize + CellSize / 5)),
		new(206, 0, 6, CommandKind.AttackTarget, new(6), TargetEntity: new(9)),
		new(230, 0, 7, CommandKind.Stop, new(8))
	];

	public NavigationGrid FiringGrid { get; } = new(21, 17);

	public SimulationWorld CreateTurretWorld()
	{
		var world = new SimulationWorld(catalog.Units, FiringGrid.Width * CellSize, FiringGrid.Height * CellSize,
			initialCapacity: 2, navigationGrid: FiringGrid, players: [new(1, "Полигон", 24)]);
		try
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(i => catalog.Units[i].Id == "turret-operator");
			foreach (int x in new[] { 11, 9 })
				world.AddInitialUnit(type, new(x * CellSize, 12 * CellSize), 1);
			return world;
		}
		catch { world.Dispose(); throw; }
	}

	public static WorldCommand[] TurretCommands =>
	[
		new(1, 0, 1, CommandKind.StartUpgrade, new(2), TargetEntity: new(2), Action: "plasma"),
		new(66, 0, 2, CommandKind.Move, new(1), new(11 * CellSize, 9 * CellSize)),
		new(66, 0, 3, CommandKind.Move, new(2), new(9 * CellSize, 9 * CellSize)),
		new(106, 0, 4, CommandKind.ForceFire, new(1), new(13 * CellSize, 4 * CellSize)),
		new(106, 0, 5, CommandKind.ForceFire, new(2), new(7 * CellSize, 4 * CellSize))
	];

	public SimulationWorld CreateGunnerWorld(string model = "heavy-gunner")
	{
		var world = new SimulationWorld(catalog.Units, FiringGrid.Width * CellSize, FiringGrid.Height * CellSize,
			initialCapacity: 2, navigationGrid: FiringGrid);
		try
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(i => catalog.Units[i].Id == model);
			world.AddInitialUnit(type, new(10 * CellSize, 11 * CellSize), 1);
			return world;
		}
		catch { world.Dispose(); throw; }
	}

	public SimulationWorld CreateHeavyInfantryWorld()
	{
		var world = CreateGunnerWorld();
		int type = Enumerable.Range(0, catalog.Units.Count).First(i => catalog.Units[i].Id == "flamethrower");
		world.AddInitialUnit(type, new(8 * CellSize, 11 * CellSize), 1);
		return world;
	}

	public static WorldCommand[] HeavyInfantryCommands =>
	[
		.. GunnerCommands,
		new(30, 0, 3, CommandKind.Move, new(2), new(8 * CellSize, 9 * CellSize)),
		new(65, 0, 4, CommandKind.ForceFire, new(2), new(8 * CellSize, 6 * CellSize))
	];

	public static WorldCommand[] GunnerCommands =>
	[
		new(30, 0, 1, CommandKind.Move, new(1), new(10 * CellSize, 9 * CellSize)),
		new(65, 0, 2, CommandKind.ForceFire, new(1), new(10 * CellSize, 5 * CellSize))
	];

	public SimulationWorld CreateFiringWorld()
	{
		var world = new SimulationWorld(catalog.Units, FiringGrid.Width * CellSize, FiringGrid.Height * CellSize,
			initialCapacity: 5, navigationGrid: FiringGrid);
		try
		{
			Add("apc", 6, 5, 1);
			Add("tank", 6, 8, 1);
			Add("ridge-howitzer", 6, 11, 1);
			Add("target-tank", 12, 5, 2);
			Add("target-tank", 13, 8, 2);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int x, int y, uint owner)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			world.AddInitialMapUnit(type, new(x * CellSize, y * CellSize), owner, isStart: false);
		}
	}

	public static WorldCommand[] FiringCommands => Enumerable.Range(0, 4).SelectMany(cycle => new WorldCommand[]
	{
		new(18 + cycle * 158, 0, cycle * 6 + 1, CommandKind.AttackTarget, new(1), TargetEntity: new(4)),
		new(46 + cycle * 158, 0, cycle * 6 + 2, CommandKind.Stop, new(1)),
		new(52 + cycle * 158, 0, cycle * 6 + 3, CommandKind.AttackTarget, new(2), TargetEntity: new(5)),
		new(88 + cycle * 158, 0, cycle * 6 + 4, CommandKind.Stop, new(2)),
		new(92 + cycle * 158, 0, cycle * 6 + 5, CommandKind.ForceFire, new(3), Position: new(14 * CellSize, 11 * CellSize)),
		new(142 + cycle * 158, 0, cycle * 6 + 6, CommandKind.Stop, new(3))
	}).ToArray();

	public NavigationGrid RocketGrid { get; } = new(28, 22);

	public SimulationWorld CreateRocketWorld()
	{
		var world = new SimulationWorld(catalog.Units, RocketGrid.Width * CellSize, RocketGrid.Height * CellSize,
			initialCapacity: 4, navigationGrid: RocketGrid);
		try
		{
			Add("rocketeer", 4);
			Add("mlrs", 8);
			Add("tomahawk", 12);
			Add("scud", 16);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int row)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			world.AddInitialUnit(type, new(6 * CellSize, row * CellSize), owner: 1);
		}
	}

	public static WorldCommand[] RocketCommands => Enumerable.Range(0, 2).SelectMany(pass => new WorldCommand[]
	{
		new(20 + pass * 310, 0, pass * 8 + 1, CommandKind.ForceFire, new(1), Position: new(11 * CellSize, 4 * CellSize)),
		new(38 + pass * 310, 0, pass * 8 + 2, CommandKind.Stop, new(1)),
		new(63 + pass * 310, 0, pass * 8 + 3, CommandKind.ForceFire, new(2), Position: new(16 * CellSize, 8 * CellSize)),
		new(99 + pass * 310, 0, pass * 8 + 4, CommandKind.Stop, new(2)),
		new(116 + pass * 310, 0, pass * 8 + 5, CommandKind.ForceFire, new(3), Position: new(21 * CellSize, 12 * CellSize)),
		new(153 + pass * 310, 0, pass * 8 + 6, CommandKind.Stop, new(3)),
		new(183 + pass * 310, 0, pass * 8 + 7, CommandKind.ForceFire, new(4), Position: new(22 * CellSize, 16 * CellSize)),
		new(230 + pass * 310, 0, pass * 8 + 8, CommandKind.Stop, new(4))
	}).ToArray();

	public SimulationWorld CreateAirStrikeWorld()
	{
		var world = new SimulationWorld(catalog.Units, RocketGrid.Width * CellSize, RocketGrid.Height * CellSize,
			initialCapacity: 10, navigationGrid: RocketGrid);
		try
		{
			Add("interceptor", 5, 20, 1);
			Add("lab-fighter", 10, 20, 1);
			Add("attack-aircraft", 15, 20, 1);
			Add("missile-tiltrotor", 20, 18, 1);
			Add("tiltrotor", 5, 5, 2);
			Add("target-tank", 10, 5, 2);
			Add("strafe-target", 15, 7, 2);
			Add("target-tank", 20, 5, 2);
			Add("scout", 15, 5, 2, 448);
			Add("scout", 15, 9, 2, -448);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int x, int y, uint owner, int offsetX = 0)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			world.AddInitialUnit(type, new(x * CellSize + offsetX, y * CellSize, catalog.Units[type].Flight?.CruiseAltitude ?? 0), owner);
		}
	}

	public static WorldCommand[] AirStrikeCommands =>
	[
		new(1, 0, 1, CommandKind.AttackTarget, new(1), TargetEntity: new(5)),
		new(1, 0, 2, CommandKind.AttackTarget, new(2), TargetEntity: new(6)),
		new(1, 0, 3, CommandKind.AttackTarget, new(3), TargetEntity: new(7)),
		new(1, 0, 4, CommandKind.AttackTarget, new(4), TargetEntity: new(8))
	];

	public SimulationWorld CreateDropWorld()
	{
		var world = new SimulationWorld(catalog.Units, RocketGrid.Width * CellSize, RocketGrid.Height * CellSize,
			initialCapacity: 2, navigationGrid: RocketGrid);
		try
		{
			Add("bomber", 11, 20);
			Add("grenade-drone", 15, 13);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int x, int y)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			world.AddInitialUnit(type, new(x * CellSize, y * CellSize, catalog.Units[type].Flight!.CruiseAltitude), 1);
		}
	}

	public static WorldCommand[] DropCommands =>
	[
		new(1, 0, 1, CommandKind.ForceFire, new(1), Position: new(11 * CellSize, 9 * CellSize)),
		new(82, 0, 2, CommandKind.ForceFire, new(2), Position: new(15 * CellSize, 11 * CellSize))
	];

	public SimulationWorld CreateInterceptionWorld()
	{
		var world = new SimulationWorld(catalog.Units, RocketGrid.Width * CellSize, RocketGrid.Height * CellSize,
			initialCapacity: 3, navigationGrid: RocketGrid);
		try
		{
			Add("tomahawk", 4, 7, 2);
			Add("scud", 4, 15, 2);
			Add("lab-air-defense", 16, 11, 1);
			return world;
		}
		catch { world.Dispose(); throw; }

		void Add(string id, int x, int y, uint owner)
		{
			int type = Enumerable.Range(0, catalog.Units.Count).First(index => catalog.Units[index].Id == id);
			world.AddInitialUnit(type, new(x * CellSize, y * CellSize), owner);
		}
	}

	public static WorldCommand[] InterceptionCommands => Enumerable.Range(0, 3).SelectMany(pass => new WorldCommand[]
	{
		new(20 + pass * 340, 0, pass * 4 + 1, CommandKind.ForceFire, new(1), Position: new(23 * CellSize, 7 * CellSize)),
		new(58 + pass * 340, 0, pass * 4 + 2, CommandKind.Stop, new(1)),
		new(130 + pass * 340, 0, pass * 4 + 3, CommandKind.ForceFire, new(2), Position: new(23 * CellSize, 15 * CellSize)),
		new(175 + pass * 340, 0, pass * 4 + 4, CommandKind.Stop, new(2))
	}).ToArray();
}

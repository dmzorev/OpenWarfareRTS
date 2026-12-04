using OpenWarfareRTS.Content;
using OpenWarfareRTS.Core;
using OpenWarfareRTS.Core.Navigation;

internal sealed class TerrainScenario(UnitCatalog catalog)
{
	public const int Width = 24;
	public const int Depth = 16;
	public const int CellSize = WorldPosition.UnitsPerCell;
	public const int RampStartX = 7;
	public const int RampStartY = 10;
	public const int PlateauStartX = 15;
	public const int PlateauStartY = 4;
	public const int ReliefEndX = 23;
	public const int ReliefEndY = 14;
	public const int RampRise = CellSize / 4;
	public const int PlateauElevation = (PlateauStartX - RampStartX) * RampRise;
	private static readonly (string Type, float X, float Y)[] Starts =
	[
		("scout", 5, 7.5f), ("scout", 5, 10), ("scout", 3, 8.5f),
		("tank", 7.5f, 6), ("apc", 8.5f, 8.0f), ("engineer", 6, 12), ("uav-operator", 4, 5), ("sniper", 3.5f, 11.5f),
		("rocketeer", 2.75f, 5.25f)
	];

	public static int UnitCount => Starts.Length + 1;
	public NavigationGrid Grid { get; } = CreateGrid();

	private static NavigationGrid CreateGrid()
	{
		var samples = new SurfaceSample[Width * Depth];
		var rises = new SurfaceRise[samples.Length];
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
		return new NavigationGrid(Width, Depth, surface: samples, rises: rises, cliffs: cliffs);

		void AddCliff(int x, int y, int crest)
		{
			cliffs.Add(new(x, y));
			samples[y * Width + x] = new(crest);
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
			world.AddInitialUnit(types["tank"], new WorldPosition(11 * CellSize, 4 * CellSize), owner: 2);
			return world;
		}
		catch { world.Dispose(); throw; }
	}
}

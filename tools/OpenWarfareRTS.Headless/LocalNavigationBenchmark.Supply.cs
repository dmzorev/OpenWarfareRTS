using OpenWarfareRTS.Core;

internal static partial class LocalNavigationBenchmark
{
    private const int StandardSupplyTicks = 2400;

    private sealed class SupplyProgress
    {
        private readonly Logistics _logistics;
        private readonly int[] _mines, _initialStock;
        private readonly TruckProgress[][] _trucks;
        private long _credits, _creditsAtStandardHorizon;
        private int? _firstCreditTick, _lastUnloadTick;
        private int _unloadsAfterStandardHorizon;

        public SupplyProgress(Logistics logistics, EntityPose[] initial, Dictionary<EntityId, int> indices)
        {
            _logistics = logistics;
            _mines = logistics.Mines.Select(id => indices[id]).ToArray();
            _initialStock = _mines.Select(i => initial[i].Supply.Amount).ToArray();
            _trucks = logistics.TrucksByMine.Select(group => group.Select(id => new TruckProgress(indices[id])).ToArray()).ToArray();
        }

        public void Read(EntityPose[] poses, Passage passage, long credits, int tick)
        {
            if (credits > 0) _firstCreditTick ??= tick;
            _credits = credits;
            if (tick <= StandardSupplyTicks) _creditsAtStandardHorizon = credits;
            for (int mine = 0; mine < _trucks.Length; mine++)
            foreach (var truck in _trucks[mine])
            {
                var pose = poses[truck.Index];
                var cargo = pose.Supply;
                if (!cargo.Automatic || cargo.Mine != _logistics.Mines[mine] || cargo.Depot != _logistics.Depot)
                    throw new InvalidOperationException($"Truck {pose.Id} lost its mine or depot assignment at tick {tick}.");
                if (cargo.Amount == cargo.Capacity && truck.Cargo < cargo.Capacity) truck.FullLoads++;
                if (truck.Cargo > cargo.Amount)
                {
                    truck.Delivered += truck.Cargo - cargo.Amount;
                    if (cargo.Amount == 0)
                    {
                        truck.Deliveries++;
                        _lastUnloadTick = tick;
                        if (tick > StandardSupplyTicks) _unloadsAfterStandardHorizon++;
                    }
                }
                truck.Cargo = cargo.Amount;

                if (TryCross(pose, passage, out bool eastbound, out bool main))
                {
                    int direction = eastbound ? 0 : 1;
                    if (main) truck.Main[direction]++;
                    else truck.Detour[direction]++;
                }
                if (pose.Previous != pose.Current) truck.LastProgress = tick;
                truck.MaxStall = Math.Max(truck.MaxStall, tick - truck.LastProgress);
            }
        }

        public object Result(EntityPose[] poses, int ticks, int tickRate, SimulationWorld world)
        {
            var trucks = _trucks.SelectMany(group => group).ToArray();
            var mines = _trucks.Select((group, i) => new
            {
                Mine = i + 1, Trucks = group.Length, Extracted = _initialStock[i] - poses[_mines[i]].Supply.Amount,
                Cargo = group.Sum(truck => truck.Cargo), FullLoads = group.Sum(truck => truck.FullLoads),
                FullUnloads = group.Sum(truck => truck.Deliveries), TrucksDelivered = group.Count(truck => truck.Delivered > 0),
                MinUnloads = group.Min(truck => truck.Deliveries), MaxUnloads = group.Max(truck => truck.Deliveries),
                Credits = group.Sum(truck => truck.Delivered)
            }).ToArray();
            if (mines.Any(mine => mine.Extracted != mine.Credits + mine.Cargo) || _credits != mines.Sum(mine => mine.Credits))
                throw new InvalidOperationException("Extracted stock differs from delivered credits plus cargo.");
            return new
            {
                world.NavigationMovementDiagnostics.RegularRouteJoins, world.NavigationMovementDiagnostics.RegularTrafficHolds,
                world.NavigationMovementDiagnostics.RegularParkingMoves, world.NavigationMovementDiagnostics.RegularQueueExits,
                world.NavigationMovementDiagnostics.ExitHolds, world.NavigationMovementDiagnostics.ExitGuards,
                world.NavigationMovementDiagnostics.DepotBypassSteps, world.NavigationMovementDiagnostics.EarlyTurnSteps,
                Credits = _credits, CreditsPerSecond = (double)_credits * tickRate / ticks, FirstCreditTick = _firstCreditTick, LastUnloadTick = _lastUnloadTick, Mines = mines,
                CreditsAfterStandardHorizon = _credits - _creditsAtStandardHorizon, UnloadsAfterStandardHorizon = _unloadsAfterStandardHorizon,
                MainEastbound = trucks.Sum(truck => truck.Main[0]), MainWestbound = trucks.Sum(truck => truck.Main[1]),
                DetourEastbound = trucks.Sum(truck => truck.Detour[0]), DetourWestbound = trucks.Sum(truck => truck.Detour[1]),
                MaxStationaryTicks = trucks.Max(truck => truck.MaxStall)
            };
        }

        private sealed class TruckProgress(int index)
        {
            public int Index { get; } = index;
            public int Cargo, FullLoads, Deliveries, LastProgress, MaxStall;
            public long Delivered;
            public readonly int[] Main = new int[2], Detour = new int[2];
        }
    }
}

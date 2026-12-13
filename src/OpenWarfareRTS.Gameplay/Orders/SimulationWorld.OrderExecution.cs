using Frent;
using OpenWarfareRTS.Core.Capture;
using OpenWarfareRTS.Core.Construction;
using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Transport;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    /// <summary>One synchronous activation or tick. No ECS handles or writable component references escape to games.</summary>
    public readonly ref struct OrderExecution
    {
        private readonly SimulationWorld _world;
        private readonly int _index;
        private readonly ref UnitOrder _order;
        private readonly ref bool _waiting;
        private readonly bool _resumed, _interrupted;
        private readonly WorldPosition[]? _continuation;

        internal OrderExecution(SimulationWorld world, int index, ref UnitOrder order, ref bool waiting,
            bool resumed = false, WorldPosition[]? continuation = null, bool interrupted = false)
        {
            _world = world;
            _index = index;
            _order = ref order;
            _waiting = ref waiting;
            _resumed = resumed;
            _continuation = continuation;
            _interrupted = interrupted;
        }

        internal Entity Entity => _world._entityHandles[_index];
        public EntityId Id => Entity.Get<EntityIdentity>().Id;
        public uint Owner => Entity.Get<OwnershipState>().Owner;
        public UnitDefinition Type => _world.TypeOf(Entity);
        public WorldPosition Position => Entity.Get<SpatialState>().Position;
        public bool Moving => Entity.Get<MotionState>().Moving;
        public long Tick => _world.Tick;
        public UnitOrder Order => _order;
        public UnitStance Stance => Entity.Get<OrderState>().Stance;
        public OrderPhase Phase => Entity.Get<OrderState>().OrderPhase;
        public void SetPhase(OrderPhase phase) => Entity.Get<OrderState>().OrderPhase = phase;
        public bool TryMove(WorldPosition destination) => _world.SetTarget(_index, destination);
        public bool Halt() { _world.Halt(_index); return true; }
        public bool Reject()
        {
            _world.EmitEvent(new(Tick, WorldEventKind.InvalidOrder, Id));
            return false;
        }

        public bool TryGetTarget(out UnitDefinition? type, out WorldPosition position, out uint owner)
        {
            if (_world.TryGetEntity(Order.Target, out var target) && _world.IsOnMap(target) &&
                _world.IsVisible(Owner, Order.Target))
            {
                type = _world.TypeOf(target);
                position = target.Get<SpatialState>().Position;
                owner = target.Get<OwnershipState>().Owner;
                return true;
            }
            type = null;
            position = default;
            owner = 0;
            return false;
        }

        public void Complete()
        {
            ref var orders = ref Entity.Get<OrderState>();
            orders.HasOrder = false;
            orders.CombatTarget = default;
            orders.OrderPhase = OrderPhase.Idle;
            _world.ClearAutomaticAim(_index);
        }

        internal CaptureSystem? Capture => _world._capture;
        internal ConstructionSystem? Construction => _world._construction;
        internal TransportSystem? Transport => _world._transport;
        internal bool CanSupportUpgrade(EntityId target) => _world.CanSupportUpgradeProject(Entity, target);
        internal bool DelegateUpgrade()
        {
            _order = Order with { Kind = UnitActionKind.UpgradeSupport };
            return _world._handlers[_order.Kind].Start(this);
        }

        internal bool StartRoute() => _world.StartRoute(_index, ref _order, _continuation, out _waiting);
        internal bool StartPatrol()
        {
            _order = Order with { PatrolRoute = [Position, .. Order.PatrolRoute!] };
            if (_world.SetPatrolLeg(_index, ref _order, 1, out _waiting)) return true;
            _world.EmitEvent(new(Tick, WorldEventKind.InvalidOrder, Id, Order.Position));
            return false;
        }

        internal bool CheckBoarding(EntityId target)
        {
            if (!_world.TryGetEntity(target, out var carrier) || !_world.IsAircraft(carrier)) return true;
            uint revision = carrier.Get<FlightState>().BoardingRevision;
            if (_resumed && Order.BoardingRevision != revision) return false;
            _order = Order with { BoardingRevision = revision };
            return true;
        }

        internal bool StartFlight() => _world.StartFlightOrder(Entity, Order);
        internal bool ReleaseAmbushDrone()
        {
            if (IsAmbushDrone(Type)) _world.DetachEscort(Id);
            return true;
        }

        internal bool CanFollow(EntityId target) => _world.CanTrackAnchor(_index, target, out int anchor) &&
            !_world.StartsAnchorCycle(_index, anchor);
        internal bool MoveToAnchor(WorldPosition point)
        {
            if (!TryMove(point)) return false;
            _order = Order with { Position = Entity.Get<MotionState>().Target };
            return true;
        }

        internal bool CanTrackContact => _world.TryGetContact(Owner, Order.ContactId, out var contact) &&
            _world.HasContactWeapon(_index, contact);
        internal bool CanForceFire => Owner != 0 && _world.ForceFireWeapon(_index, Order) is not null;
        internal void RememberTargetPosition(EntityId target) =>
            _order = Order with { Position = _world._entityHandles[_world._indices[target]].Get<SpatialState>().Position };
        internal int CombatRange => _world.CombatRange(_index);
        internal bool HasWeapon => _world.OrderWeapon(_index) is not null;
        internal bool HasAttack => _world.OrderWeapon(_index, target: Order.Target, designate: true) is not null;
        internal bool CanEngage(EntityId target, bool repair) =>
            _world.OrderWeapon(_index, repair, target, designate: !repair) is { } weapon &&
            _world.ValidTarget(_index, target, weapon, out _, explicitOrder: true);
        internal bool CanSendEscort(EntityId target) => _world.CanEscortAttack(Entity, target);

        internal void TrackAnchor() => _world.UpdateAnchorOrder(_index, _world.OrderWeapon(_index, target: Order.Target));
        internal void Patrol() => _world.UpdatePatrolOrder(_index);
        internal void AttackContact() => _world.UpdateContactOrder(_index);
        internal void ForceFire() => _world.UpdateForceFire(_index);
        internal void Engage() => _world.AdvanceCombatOrder(_index, _interrupted);
        internal void UseAbility() => _world.UpdateAbilityOrder(_index);
        internal void SupportUpgrade() => _world.UpdateUpgradeSupport(_index);
    }
}

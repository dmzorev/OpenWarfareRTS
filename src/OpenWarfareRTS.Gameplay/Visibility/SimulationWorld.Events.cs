using OpenWarfareRTS.Core.Simulation;
using OpenWarfareRTS.Core.Visibility;

namespace OpenWarfareRTS.Core;

public sealed partial class SimulationWorld
{
    private void EmitEvent(WorldEvent value)
    {
        if (value.Kind == WorldEventKind.ConstructionCompleted && IsTransitEndpoint(value.Entity)) _transitTopology++;
        var players = ObservationPlayers;
        if (players.Count != 0)
        {
            ulong audience = 0, entities = 0, targets = 0, impacts = 0;
            bool spatial = value.Kind is WorldEventKind.Spawned or WorldEventKind.Destroyed or WorldEventKind.Removed or
                WorldEventKind.WeaponFired or WorldEventKind.ProjectileImpact or WorldEventKind.ProjectileExpired or WorldEventKind.ProjectileIntercepted or
                WorldEventKind.Damaged or WorldEventKind.Repaired or WorldEventKind.AnimationPlayed or WorldEventKind.OwnerChanged or
                WorldEventKind.ActorTransformed or WorldEventKind.TransformationCompleted or
                WorldEventKind.BridgeCollapsed or WorldEventKind.BridgeRestored or WorldEventKind.TransitClosed or WorldEventKind.TransitRestored;
            uint owner = TryGetGameplayOwner(value.Entity, out uint currentOwner) ? currentOwner : value.Owner;
            for (int i = 0; i < players.Count; i++)
            {
                uint player = players[i]; ulong bit = 1ul << i;
                bool entity = IsVisible(player, value.Entity) || value.Kind == WorldEventKind.OwnerChanged && value.PreviousOwner == player, target = IsVisible(player, value.TargetEntity);
                if (entity) entities |= bit;
                if (target) targets |= bit;
                bool location = _fog is null || _fog.At(player, value.Position) == CellVisibility.Visible;
                if (value.Impact is { } impact &&
                    (_fog is null || (impact.Position == value.Position ? location : _fog.At(player, impact.Position) == CellVisibility.Visible)) &&
                    (impact.Entity == default || (impact.Entity == value.TargetEntity ? target : IsVisible(player, impact.Entity))))
                    impacts |= bit;
                bool effect = value.Kind is WorldEventKind.ProjectileImpact or WorldEventKind.ProjectileExpired;
                if (UsesSensors && (value.Kind is WorldEventKind.Damaged or WorldEventKind.Repaired) &&
                    ((ModelObservation(player, value.Entity) ?? LiveObservationFields.None) & LiveObservationFields.Health) == 0)
                    continue;
                if (spatial ? (effect ? location : value.Entity.Value != 0 ? entity : location) : owner == player || value.Owner == player) audience |= bit;
            }
            value = value with { Visibility = new(players, audience, entities, targets, impacts) };
        }
        _events.Add(value);
    }
}
